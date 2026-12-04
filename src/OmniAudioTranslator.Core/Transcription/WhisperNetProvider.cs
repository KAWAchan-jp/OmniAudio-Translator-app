using System.Text;
using OmniAudioTranslator.Core.Localization;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace OmniAudioTranslator.Core.Transcription;

/// <summary>
/// Whisper.net(whisper.cppのC#バインディング)によるローカルASR。Pythonサイドカーを使わず.NETプロセス内で完結する。
/// Whisper.netは16kHzのWAVしか受け付けないため、入力WAVを都度16kHzへリサンプルしてから渡す
/// (公式のNAudioResampleWavサンプルと同じ方式)。
/// AllRuntimesパッケージによりCPU/CUDA/CUDA12/Vulkan等のネイティブライブラリが同梱されており、
/// Whisper.net自身が起動時にハードウェアを自動検出して最適なものをロードする(GPUベンダーを問わない)。
///
/// 幻聴対策は二段構えにしている。whisper.cpp側で無音を出力させないよう<see cref="DefaultNoSpeechThreshold"/>を
/// 指定し(事前抑制)、それでも残った定型文・反復を<see cref="HallucinationFilter"/>が捨てる(事後削除)。
/// WhisperXの README が推奨する <c>condition_on_prev_text=False</c> に相当する設定も併せて入れる。
/// </summary>
public sealed class WhisperNetProvider : ITranscriptionProvider, IDisposable
{
    /// <summary>
    /// 無音を幻聴として捨てるno_speech確率のしきい値。whisper.cppの既定は0.6fだが、
    /// 無音区間で定型文が出る報告が多かったため少し厳しくする。小さくしすぎると小声の実発話を取りこぼす。
    /// </summary>
    public const float DefaultNoSpeechThreshold = 0.5f;

    private readonly WhisperFactory _factory;
    private readonly float _noSpeechThreshold;

    public WhisperNetProvider(string modelPath, float noSpeechThreshold = DefaultNoSpeechThreshold)
    {
        _factory = WhisperFactory.FromPath(modelPath);
        _noSpeechThreshold = noSpeechThreshold;
        RuntimeInfo = DescribeLoadedRuntime();
    }

    /// <summary>実際にロードされたWhisper.netのネイティブ実行バックエンド(CPU/GPU)を人間可読な文字列で表す。</summary>
    public string RuntimeInfo { get; }

    private static string DescribeLoadedRuntime() => RuntimeOptions.LoadedLibrary switch
    {
        RuntimeLibrary.Cuda => "GPU (NVIDIA CUDA)",
        RuntimeLibrary.Cuda12 => "GPU (NVIDIA CUDA 12)",
        RuntimeLibrary.Vulkan => "GPU (Vulkan)",
        RuntimeLibrary.CoreML => "GPU (Apple CoreML)",
        RuntimeLibrary.OpenVino => "GPU/NPU (Intel OpenVINO)",
        RuntimeLibrary.Cpu => "CPU",
        RuntimeLibrary.CpuNoAvx => "CPU (NoAVX)",
        _ => Strings.Get("whisper.runtime_unknown"),
    };

    public async Task<TranscriptionResult> TranscribeAsync(Stream wavStream, string language = "auto", CancellationToken cancellationToken = default)
    {
        using Stream resampled = WavResampler.To16k(wavStream);

        using WhisperProcessor processor = _factory.CreateBuilder()
            .WithLanguage(language)
            // チャンクは独立して認識する(whisper.cppは30秒窓を跨いだ時だけ前回結果を初期プロンプトに使うが、
            // 本アプリは最大15秒チャンクを毎回新しいプロセッサで処理するため実効差は小さい)。
            // それでも「文脈の引き継ぎで幻聴が連鎖する」経路を塞いでおく意図で明示する。
            .WithNoContext()
            .WithNoSpeechThreshold(_noSpeechThreshold)
            .Build();

        var segments = new List<TranscriptionSegment>();
        var textBuilder = new StringBuilder();
        string? detectedLanguage = null;

        await foreach (SegmentData segment in processor.ProcessAsync(resampled, cancellationToken).ConfigureAwait(false))
        {
            segments.Add(new TranscriptionSegment(segment.Start, segment.End, segment.Text));
            textBuilder.Append(segment.Text);
            detectedLanguage ??= segment.Language;
        }

        return new TranscriptionResult(textBuilder.ToString().Trim(), detectedLanguage, segments);
    }

    public void Dispose() => _factory.Dispose();
}
