using Benson.Core.Models;
using Benson.Core.Networking;

namespace Benson.Core.Audio;

/// <summary>
/// Where the voice pack and the speech detection come from. An address with a commit id in it always gives the same file.
/// The archives in the sherpa-onnx release that Benson used before were replaced on 25 December 2026, and from then on
/// nobody could install the pack.
/// </summary>
public static class VoicePackFiles
{
    private const string EnglishAt = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8/resolve/1ab9323565ddb038682214b292f588070a538ce2/";
    private const string MultilingualAt = "https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/resolve/2bda32ec70b097a55adaa07d9a7173915b43cc78/";

    private static readonly PinnedFile[] English =
    [
        At(EnglishAt, "encoder.int8.onnx", 652_184_296, "a32b12d17bbbc309d0686fbbcc2987b5e9b8333a7da83fa6b089f0a2acd651ab"),
        At(EnglishAt, "decoder.int8.onnx", 7_257_753, "b6bb64963457237b900e496ee9994b59294526439fbcc1fecf705b31a15c6b4e"),
        At(EnglishAt, "joiner.int8.onnx", 1_739_080, "7946164367946e7f9f29a122407c3252b680dbae9a51343eb2488d057c3c43d2"),
        At(EnglishAt, "tokens.txt", 9_384, "ec182b70dd42113aff6c5372c75cac58c952443eb22322f57bbd7f53977d497d")
    ];

    private static readonly PinnedFile[] Multilingual =
    [
        At(MultilingualAt, "encoder.int8.onnx", 652_184_281, "acfc2b4456377e15d04f0243af540b7fe7c992f8d898d751cf134c3a55fd2247"),
        At(MultilingualAt, "decoder.int8.onnx", 11_845_275, "179e50c43d1a9de79c8a24149a2f9bac6eb5981823f2a2ed88d655b24248db4e"),
        At(MultilingualAt, "joiner.int8.onnx", 6_355_277, "3164c13fc2821009440d20fcb5fdc78bff28b4db2f8d0f0b329101719c0948b3"),
        At(MultilingualAt, "tokens.txt", 93_939, "d58544679ea4bc6ac563d1f545eb7d474bd6cfa467f0a6e2c1dc1c7d37e3c35d")
    ];

    /// <summary>Silero speech detection.</summary>
    public static readonly PinnedFile SpeechDetection = new(
        "silero_vad.onnx", 643_854, "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6",
        "https://huggingface.co/R4kSo1997/sherpa-onnx-silero-vad-v5/resolve/4a6e5a75370a3ca741c950f8feda0dbed11c18ac/silero_vad.onnx",
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx");

    public static IReadOnlyList<PinnedFile> For(ParakeetModelChoice choice) =>
        choice == ParakeetModelChoice.MultilingualV3 ? Multilingual : English;

    private static PinnedFile At(string folder, string name, long bytes, string sha256) => new(name, bytes, sha256, folder + name);
}
