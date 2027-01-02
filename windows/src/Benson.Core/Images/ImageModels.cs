using Benson.Core.Models;

namespace Benson.Core.Images;

public enum ImageProvider { OpenRouter, OpenAI }

/// <summary>An AI that makes images, and whose key it runs on.</summary>
/// <param name="HasQualities">Whether it can be told how much work goes into an image.</param>
public sealed record ImageModel(string Id, string Name, ImageProvider Provider, bool HasQualities = true);

/// <summary>How much work goes into an image.</summary>
/// <param name="Id">As it stands in the settings. Empty: automatic.</param>
/// <param name="Resolution">In OpenRouter's words.</param>
/// <param name="Rendering">In OpenAI's.</param>
public sealed record ImageQuality(string Id, string Name, string Resolution, string Rendering)
{
    public static readonly ImageQuality Automatic = new("", "Automatic", "2K", "medium");
    public static readonly IReadOnlyList<ImageQuality> All = [Automatic, new("fast", "Fast", "1K", "low"), new("best", "Best", "4K", "high")];

    public static ImageQuality Of(string? id) => All.FirstOrDefault(q => q.Id == id) ?? Automatic;
}

/// <summary>The same ones as on the Mac (ImageRequest.swift).</summary>
public static class ImageModels
{
    public static readonly IReadOnlyList<ImageModel> All =
    [
        new("google/gemini-nano-banana-3", "Nano Banana 3", ImageProvider.OpenRouter),
        new("google/gemini-3.1-flash-lite-image", "Nano Banana 2 Lite", ImageProvider.OpenRouter, HasQualities: false),
        new("gpt-image-2.6-flare", "GPT Image 2.6 Flare", ImageProvider.OpenAI),
        new("gpt-image-2.6-sunburst", "GPT Image 2.6 Sunburst", ImageProvider.OpenAI)
    ];

    /// <summary>The one the user picked, when its key is there. Else the first of the provider in use, else of whichever key there is.</summary>
    public static ImageModel? InUse(string? picked, bool prefersOpenAI, bool hasOpenRouterKey, bool hasOpenAIKey, bool isPro = false)
    {
        // Benson Pro has one, and its server chooses it.
        var there = All.Where(m => m.Provider == ImageProvider.OpenRouter ? isPro ? m == All[0] : hasOpenRouterKey : hasOpenAIKey).ToList();
        return there.Find(m => m.Id == picked) ?? there.Find(m => (m.Provider == ImageProvider.OpenAI) == prefersOpenAI) ?? there.FirstOrDefault();
    }
}

/// <summary>How long images stay on the computer.</summary>
public static class ImageKeeping
{
    /// <summary>Four hours: long enough to come back to one, and nothing piles up.</summary>
    public const int DefaultMinutes = 240;

    /// <summary>0 keeps them until the user deletes them.</summary>
    public static readonly IReadOnlyList<(int Minutes, string Name)> Choices = [(5, "5 minutes"), (240, "4 hours"), (1_440, "1 day"), (0, "Never")];

    /// <summary>Where the ones are that aren't saved. It is there then, also before the first image.</summary>
    public static string Folder()
    {
        Directory.CreateDirectory(BensonPaths.ImagesDirectory);
        return BensonPaths.ImagesDirectory;
    }

    /// <summary>What stands under an image that isn't saved.</summary>
    public static string Note(int minutes) => minutes > 0 && Choices.FirstOrDefault(c => c.Minutes == minutes).Name is { } kept
        ? $"Deleted in {kept} unless you save it"
        : "Kept until you delete it";
}

/// <summary>What Settings says about images.</summary>
public static class ImageSettingsText
{
    public const string Section = "Images", Model = "Image model", ModelDetail = "Say \u201cmake an image of\u2026\u201d and it appears under the bar. Needs an OpenRouter or OpenAI key.",
        Quality = "Image quality", QualityDetail = "Best shows more detail, takes longer and costs more. Fast is the cheapest.",
        Keep = "Delete unsaved images after", KeepDetail = "The ones you save are in Downloads and stay there.", Folder = "Show Folder";

    public static readonly IReadOnlyList<(string Id, string Name)> Models = [("", "Automatic"), .. ImageModels.All.Select(static m => (m.Id, $"{m.Name} ({m.Provider})"))];
    public static readonly IReadOnlyList<(string Id, string Name)> Qualities = [.. ImageQuality.All.Select(static q => (q.Id, q.Name))];
}
