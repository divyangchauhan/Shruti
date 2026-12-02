using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using NAudio.Wave;
using Shruti.Audio.Windows;
using Shruti.Storage;
using Shruti.Workflow.Dictation;

namespace Shruti.App.WinUI;

public sealed partial class HistoryControl
{
    private static readonly Uri? TrainingEndpoint = GetTrainingEndpoint();

    private static Uri? GetTrainingEndpoint()
    {
        string? value = typeof(HistoryControl).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == "TrainingEndpoint")?.Value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return null;
#if DEBUG
        if (uri.IsLoopback && uri.Scheme == Uri.UriSchemeHttp) return uri;
#endif
        return uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }

    private async Task ConfirmTrainingRecordingAsync()
    {
        if (StartTrainingSample is not { } start) return;
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Record a training sample?",
            Content = Text("Record up to 60 seconds, then choose Stop dictation. Shruti saves this WAV and transcript on your PC. To review and share it, choose Contribute to speech training in the new entry's options."),
            PrimaryButtonText = "Start recording",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        ApplyDialogAccent(dialog);
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await start();
    }

    private async Task ReviewContributionAsync(TranscriptHistoryEntry entry, Uri endpoint)
    {
        string? path = _repository.ResolveRecording(entry.Id, entry.RecordingFileName);
        if (path is null) { Message.Text = "The linked WAV is missing from your Recordings folder."; return; }
        byte[] wav;
        try { wav = await Task.Run(() => TrainingRecording.ReadForReview(path)); }
        catch (InvalidDataException ex) { Message.Text = ex.Message; return; }

        Guid? receipt = null;
        var play = new Button { Content = "Play recording" };
        var transcript = new TextBox
        {
            Header = "Transcript to share",
            Text = string.IsNullOrWhiteSpace(entry.RawText) ? entry.Text : entry.RawText,
            AcceptsReturn = true,
            MaxLength = TrainingContribution.MaxTranscriptLength,
            MaxHeight = 150,
            TextWrapping = TextWrapping.Wrap
        };
        var consent = new CheckBox
        {
            Content = Text("This is my voice. I agree to share this recording and the reviewed words to train Shruti speech models.")
        };
        var status = Text("");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        var receiptText = Text("");
        receiptText.Visibility = Visibility.Collapsed;
        receiptText.IsTextSelectionEnabled = true;
        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(Text("Listen and correct the words to match what you said. Leave out confidential information and other people's voices."));
        panel.Children.Add(play);
        panel.Children.Add(transcript);
        panel.Children.Add(Text("Shruti's developer can listen to this sample in private Cloudflare storage and may distribute models trained with it. Samples have no automatic expiry. Email code@divyang.dev with your receipt to request deletion. Deletion applies to future training."));
        panel.Children.Add(consent);
        panel.Children.Add(status);
        panel.Children.Add(receiptText);
        var copy = new Button { Content = "Copy receipt", Visibility = Visibility.Collapsed };
        copy.Click += (_, _) =>
        {
            if (receipt is not Guid id) return;
            try { Copy(id.ToString("D")); }
            catch { status.Text = "Clipboard unavailable. Select the receipt to copy it manually."; }
        };
        panel.Children.Add(copy);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = "Contribute to speech training",
            Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto },
            PrimaryButtonText = "Send this sample",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            IsPrimaryButtonEnabled = false
        };
        ApplyDialogAccent(dialog);
        // The recording used for playback is the exact set of bytes that will be sent.
        using var audio = new WaveFileReader(new MemoryStream(wav, writable: false));
        WaveOutEvent? player = null;
        bool sending = false, submitted = false;
        void UpdateConsent() => dialog.IsPrimaryButtonEnabled = !sending && !submitted &&
            consent.IsChecked == true && !string.IsNullOrWhiteSpace(transcript.Text) &&
            transcript.Text.Length <= TrainingContribution.MaxTranscriptLength;
        consent.Checked += (_, _) => UpdateConsent();
        consent.Unchecked += (_, _) => UpdateConsent();
        transcript.TextChanged += (_, _) => UpdateConsent();
        play.Click += (_, _) =>
        {
            try
            {
                player?.Dispose();
                audio.Position = 0;
                player = new WaveOutEvent();
                player.Init(audio);
                player.Play();
            }
            catch { status.Text = "Couldn't play the recording. Check your audio output."; }
        };
        dialog.Closing += (_, args) => args.Cancel = sending;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            args.Cancel = true;
            if (sending || submitted || consent.IsChecked != true) return;
            var deferral = args.GetDeferral();
            sending = true;
            UpdateConsent();
            transcript.IsReadOnly = true;
            consent.IsEnabled = false;
            status.Text = "Sending sample…";
            try
            {
                var reviewedText = transcript.Text.Trim();
                receipt ??= await _repository.GetOrCreateTrainingReceiptAsync(entry.Id, wav, reviewedText);
                receiptText.Text = $"Receipt: {receipt:D}";
                receiptText.Visibility = copy.Visibility = Visibility.Visible;
                await TrainingContribution.SendAsync(endpoint, receipt.Value, wav, reviewedText);
                submitted = true;
                status.Text = "Sample received. Keep your receipt to request deletion.";
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                status.Text = "Too many submissions. Wait a minute and try again.";
            }
            catch (Exception)
            {
                status.Text = receipt.HasValue
                    ? "Shruti couldn't confirm receipt. Retry to send the same sample, or keep the receipt and close."
                    : "Couldn't save the receipt on this PC. The sample is still local.";
            }
            finally
            {
                sending = false;
                if (!submitted) consent.IsEnabled = true;
                UpdateConsent();
                deferral.Complete();
            }
        };
        try { await dialog.ShowAsync(); }
        finally { player?.Dispose(); }
    }
}
