using CommunityToolkit.Mvvm.Input;
using Freehand.Agents.Avalonia.Models;
using Freehand.Tts.Audio;

namespace Freehand.Agents.Avalonia.ViewModels;

public sealed partial class ChatViewModel
{
    private readonly ISpeechOutput? speechOutput;
    private CancellationTokenSource? speechCancellation;
    private ChatMessageItem? speaking;
    private bool autoSpeakQuestions = true;
    private bool chatVisible = true;

    public IRelayCommand<ChatMessageItem> ToggleSpeechCommand { get; }
    public bool HasSpeechOutput => this.speechOutput is not null;
    public bool ShowAutoSpeechSetting => this.HasSpeechOutput && this.runtime?.Settings.Workflow.Enabled == true;

    public bool AutoSpeakQuestions
    {
        get => this.autoSpeakQuestions;
        set
        {
            if (this.SetProperty(ref this.autoSpeakQuestions, value) && !value &&
                this.speaking?.Workflow?.Snapshot.IsQuestion == true)
            {
                this.StopSpeech();
            }
        }
    }

    internal void SetChatVisible(bool visible)
    {
        if (this.chatVisible == visible) return;
        this.chatVisible = visible;
        if (!visible) this.StopSpeech();
        this.ToggleSpeechCommand.NotifyCanExecuteChanged();
    }

    internal void StopSpeech()
    {
        var cancellation = this.speechCancellation;
        if (cancellation is null) return;
        this.speechCancellation = null;
        var item = this.speaking;
        if (item is not null) item.IsSpeaking = false;
        this.speaking = null;
        try
        {
            cancellation.Cancel();
        }
        catch (AggregateException ex)
        {
            if (item is not null) item.SpeechError = $"Ошибка остановки звука. {ex.GetBaseException().Message}";
        }
    }

    private bool CanSpeak(ChatMessageItem? item) => item is { HasSpeech: true } && this.chatVisible &&
        this.HasSpeechOutput && !this.IsRecordingVoice && !this.IsStoppingVoice;

    private void ToggleSpeech(ChatMessageItem? item)
    {
        if (item is null || !this.CanSpeak(item) || !this.Messages.Contains(item)) return;
        var stop = ReferenceEquals(this.speaking, item);
        this.StopSpeech();
        if (stop) return;

        this.speaking = item;
        this.speechCancellation = new CancellationTokenSource();
        item.SpeechError = null;
        item.IsSpeaking = true;
        _ = this.SpeakAsync(item, this.speechCancellation);
    }

    private async Task SpeakAsync(ChatMessageItem item, CancellationTokenSource cancellation)
    {
        try
        {
            await this.speechOutput!.SpeakAsync(item.SpeechText!, cancellation.Token);
        }
        catch (Exception ex)
        {
            if (!cancellation.IsCancellationRequested)
                item.SpeechError = $"Не удалось озвучить сообщение. {ex.Message}";
        }
        finally
        {
            // Завершение отменённого повтора не должно выключать новое воспроизведение той же карточки.
            if (ReferenceEquals(this.speechCancellation, cancellation))
            {
                this.speechCancellation = null;
                this.speaking = null;
                item.IsSpeaking = false;
            }

            cancellation.Dispose();
        }
    }
}
