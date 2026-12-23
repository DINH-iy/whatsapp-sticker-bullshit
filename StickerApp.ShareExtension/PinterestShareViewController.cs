using Foundation;
using ObjCRuntime;
using StickerApp.Core;
using UIKit;

namespace StickerApp.ShareExtension;

[Register("PinterestShareViewController")]
public sealed class PinterestShareViewController : UIViewController
{
    private UILabel message = null!;
    private UIButton save = null!;
    private string? sharedUrl;
    /// <summary>A shared video, copied out of the system's temporary file while it is still valid.</summary>
    private string? videoCopy, videoName;
    private bool sawLink, closed;
    private UILabel title = null!;

    public PinterestShareViewController(NativeHandle handle) : base(handle) { }

    public override void ViewDidLoad()
    {
        base.ViewDidLoad();
        var view = View!;
        view.BackgroundColor = UIColor.SystemBackground;
        title = new UILabel { Text = "Save Pinterest selection", Font = UIFont.BoldSystemFontOfSize(22)!, Lines = 0 };
        message = new UILabel { Text = "Reading the shared link…", Lines = 0 };
        save = UIButton.FromType(UIButtonType.System);
        save.SetTitle("Save link for Stickers", UIControlState.Normal);
        save.Enabled = false;
        save.TouchUpInside += Save;
        var cancel = UIButton.FromType(UIButtonType.System);
        cancel.SetTitle("Cancel", UIControlState.Normal);
        cancel.TouchUpInside += (_, _) => { DeleteVideoCopy(); Complete(); };
        var stack = new UIStackView([title, message, save, cancel])
        {
            Axis = UILayoutConstraintAxis.Vertical, Spacing = 20,
            TranslatesAutoresizingMaskIntoConstraints = false
        };
        view.AddSubview(stack);
        NSLayoutConstraint.ActivateConstraints([
            stack.LeadingAnchor.ConstraintEqualTo(view.SafeAreaLayoutGuide.LeadingAnchor, 24),
            stack.TrailingAnchor.ConstraintEqualTo(view.SafeAreaLayoutGuide.TrailingAnchor, -24),
            stack.TopAnchor.ConstraintEqualTo(view.SafeAreaLayoutGuide.TopAnchor, 24)
        ]);
        _ = ReadLink();
    }

    private async Task ReadLink()
    {
        try
        {
            foreach (var item in ExtensionContext?.InputItems.OfType<NSExtensionItem>() ?? [])
            {
                if (PinterestShareLink.TryParse(item.AttributedContentText?.Value, out var textUrl))
                {
                    sharedUrl = textUrl.AbsoluteUri;
                    break;
                }
                foreach (var provider in item.Attachments ?? [])
                {
                    if (videoCopy is null && provider.HasItemConformingTo(MovieType))
                    {
                        await CopyVideoAsync(provider);
                        if (videoCopy is not null) break;
                    }
                    if (provider.CanLoadObject(typeof(NSUrl)))
                    {
                        using var value = await provider.LoadObjectAsync<NSUrl>().WaitAsync(TimeSpan.FromSeconds(10));
                        if (PinterestShareLink.TryParse(value?.AbsoluteString, out var url)) sharedUrl = url.AbsoluteUri;
                        else if (value is { IsFileUrl: false }) sawLink = true;
                    }
                    if (sharedUrl is null && provider.CanLoadObject(typeof(NSString)))
                    {
                        using var value = await provider.LoadObjectAsync<NSString>().WaitAsync(TimeSpan.FromSeconds(10));
                        if (PinterestShareLink.TryParse(value?.ToString(), out var url)) sharedUrl = url.AbsoluteUri;
                        else if (value?.ToString().Contains("://", StringComparison.Ordinal) == true) sawLink = true;
                    }
                    if (sharedUrl is not null) break;
                }
                if (sharedUrl is not null) break;
            }
            if (closed) return;
            if (videoCopy is not null)
            {
                title.Text = "Send video to Stickers";
                message.Text = $"{videoName}\n\nSave it, then open Stickers to choose: a sticker with sound, only the sound, or a silent sticker.";
                save.SetTitle("Save video for Stickers", UIControlState.Normal);
                save.Enabled = true;
                return;
            }
            if (sharedUrl is null && sawLink)
            {
                // Links are explained, never downloaded.
                title.Text = "Only video files work";
                message.Text = "Stickers can’t download videos from links. Save the video to your phone first, then share the video itself. Pinterest selection links still work.";
                return;
            }
            message.Text = sharedUrl is null
                ? "Share a public Pinterest selection link. Select pins on a board, then share the selection."
                : "Save this link, then open Stickers to preview the images and choose a pack.\n\n" + sharedUrl;
            save.Enabled = sharedUrl is not null;
        }
        catch (Exception exception) when (exception is TimeoutException or InvalidOperationException or NSErrorException or IOException or UnauthorizedAccessException)
        {
            if (!closed) message.Text = "Could not read this share. Try sharing it again.";
        }
    }

    private const string MovieType = "public.movie";

    private async Task CopyVideoAsync(NSItemProvider provider)
    {
        var container = NSFileManager.DefaultManager.GetContainerUrl(PinterestShareLink.AppGroup)?.Path;
        if (container is null) return;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.LoadFileRepresentation(MovieType, (url, error) =>
        {
            // The system deletes this file when the handler returns, so it is copied here.
            try
            {
                if (url?.Path is not { } path || error is not null) { done.TrySetResult(false); return; }
                var size = new FileInfo(path).Length;
                if (size > VideoShareInbox.MaxVideoBytes) { done.TrySetException(new InvalidDataException("This video is larger than 20 MB. Trim it in Photos first, then share it again.")); return; }
                var folder = Path.Combine(container, "VideoShareTemp");
                Directory.CreateDirectory(folder);
                var copy = Path.Combine(folder, Guid.NewGuid().ToString("N") + Path.GetExtension(path));
                File.Copy(path, copy);
                videoCopy = copy;
                videoName = VideoShareInbox.CleanName(url.LastPathComponent);
                done.TrySetResult(true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { done.TrySetException(exception); }
        });
        try { await done.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
        catch (InvalidDataException exception) { if (!closed) message.Text = exception.Message; }
    }

    private void DeleteVideoCopy()
    {
        try { if (videoCopy is not null) File.Delete(videoCopy); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        videoCopy = null;
    }

    private async void Save(object? sender, EventArgs args)
    {
        if (videoCopy is not null)
        {
            save.Enabled = false;
            try
            {
                var container = NSFileManager.DefaultManager.GetContainerUrl(PinterestShareLink.AppGroup)?.Path
                    ?? throw new InvalidOperationException("The shared inbox is unavailable. Enable the App Group for Stickers and its Share Extension in the signing profiles.");
                await using (var stream = File.OpenRead(videoCopy))
                    await VideoShareInbox.SaveAsync(Path.Combine(container, VideoShareInbox.DirectoryName), stream, videoName, "video/mp4");
                DeleteVideoCopy();
                Complete();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException)
            {
                message.Text = exception.Message;
                save.Enabled = true;
            }
            return;
        }
        if (sharedUrl is null) return;
        save.Enabled = false;
        try
        {
            var container = NSFileManager.DefaultManager.GetContainerUrl(PinterestShareLink.AppGroup)?.Path
                ?? throw new InvalidOperationException("The shared inbox is unavailable. Enable the App Group for Stickers and its Share Extension in the signing profiles.");
            PinterestShareInboxFiles.Save(container, sharedUrl);
            Complete();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            message.Text = exception.Message;
            save.Enabled = true;
        }
    }

    private void Complete()
    {
        closed = true;
        ExtensionContext?.CompleteRequest([], null);
    }

    protected override void Dispose(bool disposing)
    {
        closed = true;
        if (disposing) DeleteVideoCopy();
        base.Dispose(disposing);
    }
}
