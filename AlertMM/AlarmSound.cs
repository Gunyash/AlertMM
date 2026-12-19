using Windows.Media.Core;
using Windows.Media.Playback;

namespace AlertMM;

internal sealed class AlarmSound : IDisposable
{
    private static readonly string BundledSoundPath =
        Path.Combine(AppContext.BaseDirectory, "alarm_sound.mp3");

    private CancellationTokenSource? _playback;

    // Start and Stop are called from the UI thread. Failure notifications can arrive on a worker thread.
    public event Action<string>? PlaybackFailed;

    public void Start(string soundPath)
    {
        Stop();
        _playback = new CancellationTokenSource();
        _ = PlayAlarmAsync(soundPath, _playback.Token);
    }

    public void Stop()
    {
        _playback?.Cancel();
        _playback?.Dispose();
        _playback = null;
    }

    public void Dispose() => Stop();

    private async Task PlayAlarmAsync(string soundPath, CancellationToken cancellationToken)
    {
        try
        {
            await PlayFileAsync(soundPath, cancellationToken).ConfigureAwait(false);

            if (!string.Equals(soundPath, BundledSoundPath, StringComparison.OrdinalIgnoreCase))
            {
                await PlayFileAsync(BundledSoundPath, cancellationToken).ConfigureAwait(false);
            }

            await Task.Run(() => PlayFallbackToneAsync(cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!cancellationToken.IsCancellationRequested)
            {
                PlaybackFailed?.Invoke($"Не удалось включить резервный сигнал. {exception.Message}");
            }
        }
    }

    private async Task PlayFileAsync(string soundPath, CancellationToken cancellationToken)
    {
        string error;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(soundPath))
            {
                throw new FileNotFoundException("Звуковой файл отсутствует.", soundPath);
            }

            using var source = MediaSource.CreateFromUri(new Uri(soundPath, UriKind.Absolute));
            using var player = new MediaPlayer
            {
                AudioCategory = MediaPlayerAudioCategory.Alerts,
                IsLoopingEnabled = true,
                Volume = 1,
            };
            player.CommandManager.IsEnabled = false;
            var failure = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            player.MediaFailed += (_, args) =>
            {
                var message = args.ErrorMessage;
                failure.TrySetResult(string.IsNullOrWhiteSpace(message) ? args.Error.ToString() : message);
            };
            player.Source = source;
            cancellationToken.ThrowIfCancellationRequested();
            player.Play();

            error = await failure.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            error = exception.Message;
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            PlaybackFailed?.Invoke($"Не удалось воспроизвести {soundPath}. {error}");
        }
    }

    private static async Task PlayFallbackToneAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            Console.Beep(880, 350);
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }
    }
}
