namespace Supertonic.Tts.Inference;

/// <summary>Runtime settings for the engine, kept DI-agnostic.</summary>
/// <param name="IntraOpThreads">Число потоков на один вывод; 0 — решает OnnxRuntime.</param>
/// <param name="IdleUnload">Простой, после которого модель выгружается; 0 — не выгружать.</param>
public sealed record TtsEngineSettings(int InferenceSteps, int MaxConcurrency, int IntraOpThreads = 0, TimeSpan IdleUnload = default);
