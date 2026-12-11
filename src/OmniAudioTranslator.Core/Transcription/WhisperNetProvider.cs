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
/// 幻聴対策は二段構えにしている。whisper.cpp側で無音を出力させないよう<see cref="WhisperDecodeDefaults.NoSpeechThreshold"/>を
/// 指定し(事前抑制)、それでも残った定型文・反復を<see cref="HallucinationFilter"/>が捨てる(事後削除)。
/// WhisperXの README が推奨する <c>condition_on_prev_text=False</c> に相当する設定も併せて入れる。
/// さらに、entropy/logprobしきい値に引っかかったチャンクだけ温度を上げて再デコードし、
/// 反復・崩壊した出力を救済する(正常チャンクは1回のgreedy推論のまま)。
/// </summary>
public sealed class WhisperNetProvider : ITranscriptionProvider, IDisposable
{
    private readonly WhisperFactory _factory;
    private readonly float _noSpeechThreshold;
    private readonly string? _initialPrompt;

    public WhisperNetProvider(
        string modelPath,
        float noSpeechThreshold = WhisperDecodeDefaults.NoSpeechThreshold,
        string? initialPrompt = null)
    {
        _factory = WhisperFactory.FromPath(modelPath);
        _noSpeechThreshold = noSpeechThreshold;
        _initialPrompt = WhisperPrompt.Normalize(initialPrompt);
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

        Whisper.net.WhisperProcessorBuilder builder = _factory.CreateBuilder()
            .WithLanguage(language)
            // チャンクは独立して認識する(whisper.cppは30秒窓を跨いだ時だけ前回結果を初期プロンプトに使うが、
            // 本アプリは最大15秒チャンクを毎回新しいプロセッサで処理するため実効差は小さい)。
            // それでも「文脈の引き継ぎで幻聴が連鎖する」経路を塞いでおく意図で明示する。
            .WithNoContext()
            // 失敗チャンクのみ高温へフォールバックする。entropy/logprobの既定しきい値を超えた
            // (反復・崩壊した)出力だけを、temperature_incずつ上げて引き直す。
            .WithTemperature(WhisperDecodeDefaults.Temperature)
            .WithTemperatureInc(WhisperDecodeDefaults.TemperatureIncrement)
            .WithEntropyThreshold(WhisperDecodeDefaults.EntropyThreshold)
            .WithLogProbThreshold(WhisperDecodeDefaults.LogProbThreshold)
            // 空白出力の抑制はWhisper.netの既定で有効(無効化するWithoutSuppressBlankのみ公開)。
            // no_speech_thresholdはWhisper.net上[EXPERIMENTAL]表記。将来の挙動変化に注意する。
            .WithNoSpeechThreshold(_noSpeechThreshold);

        // 固有名詞・ゲーム用語を認識しやすくする。未設定なら従来どおりプロンプトなし。
        if (_initialPrompt is not null)
        {
            builder = builder.WithPrompt(_initialPrompt);
        }

        using WhisperProcessor processor = builder.Build();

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
