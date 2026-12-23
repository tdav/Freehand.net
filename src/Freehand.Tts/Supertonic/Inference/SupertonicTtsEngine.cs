using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Supertonic.Tts.Abstractions;
using Supertonic.Tts.Voices;

namespace Supertonic.Tts.Inference;

/// <summary>
/// Supertonic 3 inference engine (single-text synthesis), ported from the official
/// C# example. Thread-safe for concurrent calls up to <c>MaxConcurrency</c>.
/// </summary>
public sealed class SupertonicTtsEngine : ITtsEngine, IDisposable
{
    private const float SilenceDuration = 0.3f;

    private readonly TtsEngineSettings settings;
    private readonly SemaphoreSlim gate;
    private readonly CancellationTokenSource stopping = new();
    private int running;
    private int disposed;

    private readonly TimeProvider time;
    private readonly Action<string>? log;
    private IdleResource<ModelSessions>? sessions;
    private UnicodeProcessor? textProcessor;
    private TtsModelConfig? config;
    private readonly Dictionary<string, VoiceStyle> voices = new();

    /// <summary>Четыре сессии ONNX как одно целое: грузятся и выгружаются вместе.</summary>
    private sealed class ModelSessions : IDisposable
    {
        public InferenceSession DurationPredictor { get; }
        public InferenceSession TextEncoder { get; }
        public InferenceSession VectorEstimator { get; }
        public InferenceSession Vocoder { get; }

        public ModelSessions(string onnxDir, int intraOpThreads)
        {
            using var options = new SessionOptions { IntraOpNumThreads = intraOpThreads };
            var created = new List<InferenceSession>();
            try
            {
                foreach (var name in new[] { "duration_predictor", "text_encoder", "vector_estimator", "vocoder" })
                {
                    created.Add(new InferenceSession(Path.Combine(onnxDir, name + ".onnx"), options));
                }
            }
            catch
            {
                // Не загрузилась одна из сессий — уже созданные не должны остаться в памяти.
                foreach (var session in created) { session.Dispose(); }
                throw;
            }
            this.DurationPredictor = created[0];
            this.TextEncoder = created[1];
            this.VectorEstimator = created[2];
            this.Vocoder = created[3];
        }

        public void Dispose()
        {
            this.DurationPredictor.Dispose();
            this.TextEncoder.Dispose();
            this.VectorEstimator.Dispose();
            this.Vocoder.Dispose();
        }
    }

    public SupertonicTtsEngine(TtsEngineSettings settings, TimeProvider? time = null, Action<string>? log = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(settings.IntraOpThreads);
        ArgumentOutOfRangeException.ThrowIfLessThan(settings.IdleUnload, TimeSpan.Zero);
        this.settings = settings;
        this.time = time ?? TimeProvider.System;
        this.log = log;
        this.gate = new SemaphoreSlim(Math.Max(1, settings.MaxConcurrency));
    }

    public bool IsReady { get; private set; }
    /// <summary>Сессии ONNX сейчас в памяти (при выгруженной модели <see cref="IsReady"/> остаётся true).</summary>
    public bool IsModelLoaded => this.sessions?.IsLoaded ?? false;
    public int SampleRate => this.config?.SampleRate ?? 0;
    public IReadOnlyList<VoiceDescriptor> Voices => VoiceCatalog.All;

    public void Initialize(string modelsPath)
    {
        var onnxDir = Path.Combine(modelsPath, "onnx");
        var voicesDir = Path.Combine(modelsPath, "voice_styles");

        this.config = TtsModelConfig.Load(Path.Combine(onnxDir, "tts.json"));
        this.textProcessor = UnicodeProcessor.FromFile(Path.Combine(onnxDir, "unicode_indexer.json"));

        this.voices.Clear();
        foreach (var voice in VoiceCatalog.All)
        {
            this.voices[voice.Id] = VoiceStyle.FromFile(Path.Combine(voicesDir, $"{voice.Id}.json"));
        }

        this.sessions?.Dispose();
        this.sessions = new IdleResource<ModelSessions>(
            () => new ModelSessions(onnxDir, this.settings.IntraOpThreads), this.settings.IdleUnload, this.time, this.log);
        // Первая загрузка сразу: ошибка модели видна при запуске, первый запрос быстрый.
        this.sessions.AcquireAsync(CancellationToken.None).GetAwaiter().GetResult().Dispose();

        this.IsReady = true;
    }

    public async Task<float[]> SynthesizeAsync(string text, string voice, string language, float speed, CancellationToken ct)
    {
        if (!this.IsReady)
        {
            throw new InvalidOperationException("TTS engine is not initialized yet.");
        }
        if (!this.voices.TryGetValue(voice, out var style))
        {
            throw new ArgumentException($"Unknown voice: {voice}", nameof(voice));
        }
        if (!SupportedLanguages.IsSupported(language))
        {
            throw new ArgumentException($"Invalid language: {language}", nameof(language));
        }

        // Остановка отменяет и ожидающих в очереди, и идущие выводы.
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, this.stopping.Token);
        var token = linked.Token;
        // Аренда берётся до ожидания ворот: очередь тоже удерживает модель, выгрузка не случается между ними.
        IdleLease<ModelSessions> lease;
        try
        {
            lease = await this.sessions!.AcquireAsync(token);
        }
        catch (ObjectDisposedException) when (this.stopping.IsCancellationRequested)
        {
            throw new OperationCanceledException(token); // остановка: для вызывающего это отмена, как раньше
        }
        using var leaseScope = lease;
        await this.gate.WaitAsync(token);
        // Сначала счётчик, потом проверка остановки: Dispose сначала отменяет, потом смотрит счётчик,
        // поэтому вывод либо виден Dispose, либо сам видит остановку.
        Interlocked.Increment(ref this.running);
        try
        {
            token.ThrowIfCancellationRequested();
            return await Task.Run(() => Synthesize(text, language, style, speed, lease.Value, token), token);
        }
        finally
        {
            Interlocked.Decrement(ref this.running);
            this.gate.Release();
        }
    }

    private float[] Synthesize(string text, string language, VoiceStyle style, float speed, ModelSessions models, CancellationToken ct)
    {
        if (language == "ru")
        {
            text = RussianTextPreparer.Prepare(text);
        }

        int maxLen = (language == "ko" || language == "ja") ? 120 : 300;
        var chunks = TextChunker.ChunkText(text, maxLen);

        var wavCat = new List<float>();
        float durCat = 0.0f;

        foreach (var chunk in chunks)
        {
            ct.ThrowIfCancellationRequested();
            var (wav, duration) = InferChunk(chunk, language, style, speed, models, ct);
            if (wavCat.Count == 0)
            {
                wavCat.AddRange(wav);
                durCat = duration;
            }
            else
            {
                int silenceLen = (int)(SilenceDuration * SampleRate);
                wavCat.AddRange(new float[silenceLen]);
                wavCat.AddRange(wav);
                durCat += duration + SilenceDuration;
            }
        }

        int finalLen = Math.Min(wavCat.Count, (int)(SampleRate * durCat));
        var result = new float[finalLen];
        wavCat.CopyTo(0, result, 0, finalLen);
        return result;
    }

    private (float[] wav, float duration) InferChunk(string text, string language, VoiceStyle style, float speed, ModelSessions models, CancellationToken ct)
    {
        var (textIds, textMask) = this.textProcessor!.Encode(text, language);
        int seqLen = textIds.Length;

        var textIdsTensor = new DenseTensor<long>(textIds, new[] { 1, seqLen });
        var textMaskTensor = new DenseTensor<float>(textMask[0][0], new[] { 1, 1, seqLen });
        var styleTtlTensor = new DenseTensor<float>(style.Ttl, style.TtlShape);
        var styleDpTensor = new DenseTensor<float>(style.Dp, style.DpShape);

        // 1. Duration predictor
        var dpInputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("text_ids", textIdsTensor),
            NamedOnnxValue.CreateFromTensor("style_dp", styleDpTensor),
            NamedOnnxValue.CreateFromTensor("text_mask", textMaskTensor)
        };
        using var dpOutputs = models.DurationPredictor.Run(dpInputs);
        float duration = dpOutputs.First(o => o.Name == "duration").AsTensor<float>().ToArray()[0] / speed;

        // 2. Text encoder (kept alive through the denoise loop)
        var textEncInputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("text_ids", textIdsTensor),
            NamedOnnxValue.CreateFromTensor("style_ttl", styleTtlTensor),
            NamedOnnxValue.CreateFromTensor("text_mask", textMaskTensor)
        };
        using var textEncOutputs = models.TextEncoder.Run(textEncInputs);
        var textEmbTensor = textEncOutputs.First(o => o.Name == "text_emb").AsTensor<float>();

        // 3. Noisy latent geometry + sampling
        float wavLenMax = duration * SampleRate;
        long wavLength = (long)(duration * SampleRate);
        int chunkSize = this.config!.BaseChunkSize * this.config.ChunkCompressFactor;
        int latentLen = (int)((wavLenMax + chunkSize - 1) / chunkSize);
        int latentDim = this.config.LatentDim * this.config.ChunkCompressFactor;

        var latentMask = TensorHelpers.GetLatentMask(
            new[] { wavLength }, this.config.BaseChunkSize, this.config.ChunkCompressFactor);
        var latentMaskRow = latentMask[0][0];

        var xt = new float[latentDim * latentLen];
        var random = new Random();
        for (int d = 0; d < latentDim; d++)
        {
            for (int t = 0; t < latentLen; t++)
            {
                double u1 = 1.0 - random.NextDouble();
                double u2 = 1.0 - random.NextDouble();
                float noise = (float)(Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2));
                xt[d * latentLen + t] = noise * latentMaskRow[t];
            }
        }

        var latentShape = new[] { 1, latentDim, latentLen };
        var latentMaskShape = new[] { 1, 1, latentLen };
        int totalStep = this.settings.InferenceSteps;
        var totalStepTensor = new DenseTensor<float>(new[] { (float)totalStep }, new[] { 1 });

        // 4. Iterative denoising
        for (int step = 0; step < totalStep; step++)
        {
            ct.ThrowIfCancellationRequested(); // остановка не ждёт конца всей части
            var noisyTensor = new DenseTensor<float>((float[])xt.Clone(), latentShape);
            var latentMaskTensor = new DenseTensor<float>((float[])latentMaskRow.Clone(), latentMaskShape);
            var currentStepTensor = new DenseTensor<float>(new[] { (float)step }, new[] { 1 });

            var vectorEstInputs = new List<NamedOnnxValue>
            {
                NamedOnnxValue.CreateFromTensor("noisy_latent", noisyTensor),
                NamedOnnxValue.CreateFromTensor("text_emb", textEmbTensor),
                NamedOnnxValue.CreateFromTensor("style_ttl", styleTtlTensor),
                NamedOnnxValue.CreateFromTensor("text_mask", textMaskTensor),
                NamedOnnxValue.CreateFromTensor("latent_mask", latentMaskTensor),
                NamedOnnxValue.CreateFromTensor("total_step", totalStepTensor),
                NamedOnnxValue.CreateFromTensor("current_step", currentStepTensor)
            };

            using var vectorEstOutputs = models.VectorEstimator.Run(vectorEstInputs);
            var denoised = vectorEstOutputs.First(o => o.Name == "denoised_latent").AsTensor<float>();
            for (int i = 0; i < xt.Length; i++)
            {
                xt[i] = denoised.GetValue(i);
            }
        }

        // 5. Vocoder
        var vocoderInputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("latent", new DenseTensor<float>(xt, latentShape))
        };
        using var vocoderOutputs = models.Vocoder.Run(vocoderInputs);
        var wav = vocoderOutputs.First(o => o.Name == "wav_tts").AsTensor<float>().ToArray();

        // Trim to the predicted duration (matches the example's per-utterance trim).
        int wavLen = Math.Min(wav.Length, (int)(SampleRate * duration));
        var trimmed = new float[wavLen];
        Array.Copy(wav, trimmed, wavLen);
        return (trimmed, duration);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref this.disposed, 1) == 1)
        {
            return;
        }

        this.stopping.Cancel();
        // Сессии освобождаются только после завершения идущих выводов: иначе Run падает с 0xC0000005.
        // Ждём не дольше 40 с (служба ждёт остановку 60 с). Не дождались — сессии НЕ освобождаем:
        // лучше утечка при выходе процесса, чем обращение к освобождённой памяти.
        if (!SpinWait.SpinUntil(() => Volatile.Read(ref this.running) == 0, TimeSpan.FromSeconds(40)))
        {
            return;
        }

        this.sessions?.Dispose();
    }
}
