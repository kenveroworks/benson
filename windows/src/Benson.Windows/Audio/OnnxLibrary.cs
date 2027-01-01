using System.IO;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Benson.Windows.Audio;

/// <summary>
/// Finds ONNX Runtime for the networks that Benson runs itself: its voices, and the voice pack where the speech library is
/// refused. The one that comes with Benson is taken first. It is not signed, and some computers refuse that; Windows has
/// one of its own, signed by Microsoft, and that one is taken then.
/// </summary>
internal static class OnnxLibrary
{
    private const string Name = "onnxruntime";
    /// <summary>The version whose calls the C# side makes. An older library has no answer to them.</summary>
    private const uint Calls = 17;

    /// <summary>Where else it may be. Tests add theirs.</summary>
    internal static readonly List<string> Others =
        OperatingSystem.IsWindows() ? [Path.Combine(Environment.SystemDirectory, "onnxruntime.dll")] : [];

    private static readonly Lazy<(IntPtr Library, string Problem)> Found = new(() => Find(Bundled, Others));

    static OnnxLibrary() =>
        NativeLibrary.SetDllImportResolver(typeof(InferenceSession).Assembly, (name, _, _) => name == Name ? Found.Value.Library : IntPtr.Zero);

    /// <summary>Why none can be used, in one line, or null when one can. Asked before the first network is made: the C#
    /// side asks for the library only once, and never again after a failure.</summary>
    public static string? Problem => Found.Value.Library == IntPtr.Zero ? Found.Value.Problem : null;

    public static void ThrowIfMissing()
    {
        if (Problem is { } problem) throw new DllNotFoundException(problem);
    }

    internal static (IntPtr Library, string Problem) Find(Func<IntPtr> bundled, IEnumerable<string> others)
    {
        string? problem = null;
        foreach (var load in others.Where(File.Exists).Select(path => (Func<IntPtr>)(() => NativeLibrary.Load(path))).Prepend(bundled))
        {
            try
            {
                IntPtr library = load();
                if (Takes(library)) return (library, "");
                problem ??= "ONNX Runtime is too old.";
            }
            catch (Exception e)
            {
                problem ??= e.Message.Split('\n', 2)[0].Trim();
            }
        }
        return (IntPtr.Zero, problem ?? "There is no ONNX Runtime.");
    }

    private static IntPtr Bundled() => NativeLibrary.Load(Name, typeof(InferenceSession).Assembly, null);

    private static unsafe bool Takes(IntPtr library)
    {
        if (!NativeLibrary.TryGetExport(library, "OrtGetApiBase", out IntPtr start)) return false;
        var getApi = *(delegate* unmanaged[Stdcall]<uint, IntPtr>*)((delegate* unmanaged[Stdcall]<IntPtr>)start)();
        return getApi(Calls) != IntPtr.Zero;
    }
}
