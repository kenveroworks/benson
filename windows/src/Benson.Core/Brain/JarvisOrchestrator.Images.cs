using Benson.Core.Images;
using Benson.Core.Models;

namespace Benson.Core.Brain;

/// <summary>Images that the user asks for (<see cref="ImageDesk"/>).</summary>
public sealed partial class JarvisOrchestrator
{
    /// <summary>The app gives it where it can show them. Null: there are none, and the model hears of none.</summary>
    public ImageDesk? Images
    {
        get => _images;
        set
        {
            _images = value;
            if (value is not null) value.Changed += () => Volatile.Write(ref _inFrontAtImage, _ax.GetFrontmostApp().Pid);
        }
    }
    private ImageDesk? _images;

    /// <summary>The app that was in front when the image came or was last changed.</summary>
    private int _inFrontAtImage;
    /// <summary>When Benson last did something that has nothing to do with an image.</summary>
    private long _didOtherAt;

    private void DidOther() => Volatile.Write(ref _didOtherAt, Environment.TickCount64);

    /// <summary>
    /// "It" is the image that shows: it has only just come or changed, and since then neither Benson did something else nor the user
    /// went to another app.
    /// </summary>
    private bool IsItTheImage()
    {
        if (Images is not { IsShowing: true, Picture: not null } desk) return false;
        long at = desk.DealtWithAt;
        if (at <= Volatile.Read(ref _didOtherAt) || Environment.TickCount64 - at > JustNow.TotalMilliseconds) return false;
        int before = Volatile.Read(ref _inFrontAtImage), now = _ax.GetFrontmostApp().Pid;
        // Benson's own window is in front while the image fills the screen or is written about.
        return before == now || before == Environment.ProcessId || now == Environment.ProcessId;
    }

    /// <summary>The user says which app they mean, by its name or a part of it.</summary>
    private static bool IsNamed(string app, string words) =>
        app.Split((char[])[' ', '-', '.'], StringSplitOptions.RemoveEmptyEntries).Any(part => part.Length > 2 && words.Contains(part, StringComparison.OrdinalIgnoreCase));

    /// <summary>Has an image made or changed on the side, or does something with the one that shows.</summary>
    private SingleExecResult Image(ActionStep step)
    {
        if (Images is not { } desk) return new(false, "images are missing in this copy of Benson");
        if (IsUntrustedCommand) return new(false, "only the user can ask for an image");
        string kind = (step.Kind ?? string.Empty).ToLowerInvariant(), asked = (step.Text ?? string.Empty).Trim();
        bool isFromWallpaper = string.Equals(step.Path, "wallpaper", StringComparison.OrdinalIgnoreCase);
        // One that is still to be made. Where there is none to take, what should be on it says the same.
        bool isNewWallpaper = kind == "new_wallpaper" || kind == "wallpaper" && asked.Length > 0 && !desk.IsMaking && !(desk.IsShowing && desk.Picture is not null);
        if (kind is "" or "new" or "change" || isNewWallpaper)
        {
            if (asked.Length == 0) return new(false, "missing `text`: what it should show");
            if (kind == "change" && desk.Picture is null && !desk.IsMaking && !isFromWallpaper) return new(false, "there is no image to change. Say in text all it should show, without kind");
            if (desk.Model is null) return new(false, ImageRequest.Explain(new ImageException(ImageProblem.NoKey)));
            desk.Make(asked, isChange: kind == "change", isFromWallpaper);
            if (isNewWallpaper)
            {
                desk.MakeWallpaper();
                return new(true, "it is being made and becomes their wallpaper by itself when it is ready. The user already sees its card under the bar. That is all: say nothing about it");
            }
            return new(true, "it is being made. The user already sees its card under the bar, and the image comes there by itself. That is all: say nothing about it");
        }
        // Also one that is still being made, which then isn't.
        if (kind == "close" && desk.IsShowing)
        {
            desk.Close();
            return new(true, "it is closed");
        }
        if (kind == "wallpaper")
        {
            return desk.MakeWallpaper() switch
            {
                ImageDesk.Wallpaper.Done => new(true, "it is their wallpaper now"),
                ImageDesk.Wallpaper.WhenReady => new(true, "it is still being made, and becomes their wallpaper by itself when it is ready. That is all"),
                ImageDesk.Wallpaper.NoImage => new(false, "there is no image"),
                _ => new(false, "the system did not take it as the wallpaper. `save` puts it into Downloads")
            };
        }
        if (desk.Picture is null) return new(false, desk.IsMaking ? "it is still being made" : "there is no image");
        switch (kind)
        {
            case "large" or "full" or "small" or "show":
                desk.Show(kind switch { "large" => ImageForm.Large, "full" => ImageForm.Full, "small" => ImageForm.Small, _ => desk.Form });
                return new(true, "the user sees it");
            case "back":
                return desk.Back() ? new(true, "the user sees the one before") : new(false, "there is none before it");
            case "save":
                return desk.Save() is { } file ? new(true, $"saved in Downloads as {Path.GetFileName(file)}") : new(false, "it could not be saved in Downloads");
            case "close":
                return new(true, "it was closed already");
            default:
                return new(false, "kind is change, large, full, small, back, save, wallpaper, new_wallpaper or close");
        }
    }
}
