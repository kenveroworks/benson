using System.Runtime.InteropServices;
using Benson.Core.Audio;

namespace Benson.Windows.Native;

/// <summary>Everyday English words, as Windows' own spell checker knows them.</summary>
public sealed class WindowsEverydayWords : IEverydayWords
{
    private readonly Lock _lock = new();
    private List<ISpellChecker>? _checkers;

    public bool? Contains(string word)
    {
        lock (_lock)
        {
            try
            {
                _checkers ??= Checkers();
                if (_checkers.Count == 0) return null;
                return _checkers.Any(checker => checker.Check(word.ToLowerInvariant()).Next(out _) != 0);
            }
            catch (Exception failure) when (failure is COMException or InvalidCastException or NotImplementedException or UnauthorizedAccessException)
            {
                _checkers = [];
                return null;
            }
        }
    }

    private static List<ISpellChecker> Checkers()
    {
        var factory = (ISpellCheckerFactory)new SpellCheckerFactory();
        return [.. new[] { "en-US", "en-GB" }.Where(factory.IsSupported).Select(factory.CreateSpellChecker)];
    }

    [ComImport, Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC")]
    private class SpellCheckerFactory;

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IntPtr SupportedLanguages();
        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string language);
        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string language);
    }

    // Only as much of each as is used: what comes after these in the real ones is left out.
    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        IntPtr LanguageTag();
        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        /// <returns>0 with a mistake, 1 when there is none left.</returns>
        [PreserveSig]
        int Next([MarshalAs(UnmanagedType.IUnknown)] out object? mistake);
    }
}
