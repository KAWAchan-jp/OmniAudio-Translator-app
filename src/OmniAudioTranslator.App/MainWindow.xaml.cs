using System.IO;
using System.Windows;
using System.Windows.Controls;
using OmniAudioTranslator.App.Views;
using OmniAudioTranslator.Core.Capture;
using OmniAudioTranslator.Core.Diagnostics;
using OmniAudioTranslator.Core.Localization;
using OmniAudioTranslator.Core.Orchestration;
using OmniAudioTranslator.Core.Settings;
using OmniAudioTranslator.Core.Transcription;
using OmniAudioTranslator.Core.Translation;
using OmniAudioTranslator.Core.Groq;

namespace OmniAudioTranslator.App;

public partial class MainWindow : Window
{
    private static readonly (string Key, string Tag)[] SourceLanguageOptions =
    [
        ("language.auto", "auto"),
        ("language.ja", "ja"),
        ("language.en", "en"),
        ("language.zh", "zh"),
        ("language.ko", "ko"),
        ("language.es", "es"),
        ("language.fr", "fr"),
        ("language.de", "de"),
        ("language.ru", "ru"),
        ("language.pt", "pt"),
        ("language.it", "it"),
    ];

    private static readonly (string Key, string Tag)[] TargetLanguageOptions =
    [
        ("language.ja", "ja"),
        ("language.en", "en"),
        ("language.zh", "zh"),
        ("language.ko", "ko"),
        ("language.es", "es"),
        ("language.fr", "fr"),
        ("language.de", "de"),
        ("language.ru", "ru"),
        ("language.pt", "pt"),
        ("language.it", "it"),
    ];

    private static readonly string[] TranslationProviderKeys =
    [
        "translation_provider.none",
        "translation_provider.google_free",
        "translation_provider.deepl",
        "translation_provider.groq",
        "translation_provider.gemini",
    ];

    private const int GroqTranslationProviderIndex = 3;
    private const int GeminiProviderIndex = 4;
    private const double DefaultChunkIntervalMinimumSeconds = 2;

    private static readonly string[] TranscriptionProviderKeys =
    [
        "transcription_provider.whisper",
        "transcription_provider.groq",
    ];

    private readonly SettingsStore _settingsStore = new();

    private CapturableWindow? _selectedWindow;
    private TranslationSessionService? _session;
    private OverlayWindow? _overlay;
    private ITranscriptionProvider? _transcriptionProvider;
    private ITranslationProvider? _translationProvider;
    private IGroqRateLimitSource? _translationUsageSource;
    private IGroqRateLimitSource? _asrUsageSource;
    private GroqRateLimitSnapshot? _translationUsage;
    private GroqRateLimitSnapshot? _asrUsage;
    private GroqTokenUsage _translationTokenUsage;
    private GroqTokenUsage _asrTokenUsage;
    private SileroSpeechGate? _speechGate;
    private OverlaySettings _overlaySettings;
    private DisplaySettingsWindow? _displaySettingsWindow;
    private string? _engineInfo;
    private bool _suppressLanguageEvents;
    private bool _suppressChunkIntervalEvents;
    private bool _suppressVadThresholdEvents;
    private bool _suppressEndSilenceEvents;
    private bool _suppressApiKeyEvents;
    private bool _suppressTranslationSelectionEvents = true;
    private bool _suppressTranscriptionSelectionEvents = true;
    private bool _suppressGlossaryEvents;
    // フッターの発話検出統計。言語切替のたびに再描画できるよう最新値を保持する。
    private SpeechCheckStats _speechStats;

    public MainWindow()
    {
        InitializeComponent();

        // 表示中のバージョンをビルド時に埋め込まれたアセンブリ情報から取る。
        // Directory.Build.propsの<Version>が反映されるため、リリースごとに自動で切り替わる。
        VersionText.Text = $"v{typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";

        _overlaySettings = _settingsStore.LoadOverlaySettings();
        RestoreMainWindowPosition();

        AppLanguage savedLanguage = _settingsStore.LoadLanguage();
        Strings.CurrentLanguage = savedLanguage;

        _suppressLanguageEvents = true;
        LanguageCombo.SelectedIndex = savedLanguage == AppLanguage.English ? 1 : 0;
        _suppressLanguageEvents = false;

        _suppressChunkIntervalEvents = true;
        ChunkIntervalSlider.Value = _settingsStore.LoadChunkMillis() / 1000.0;
        _suppressChunkIntervalEvents = false;

        _suppressVadThresholdEvents = true;
        VadThresholdSlider.Value = _settingsStore.LoadVadThresholdPercent();
        _suppressVadThresholdEvents = false;

        _suppressEndSilenceEvents = true;
        EndSilenceSlider.Value = _settingsStore.LoadEndOfSpeechSilenceMillis();
        _suppressEndSilenceEvents = false;

        LoadSavedApiKeys();
        ApplyLocalizedText();
        RestoreTranslationSelections();
        _suppressTranslationSelectionEvents = false;
        RestoreTranscriptionSelections();
        _suppressTranscriptionSelectionEvents = false;
        StatusText.Text = Strings.Get("mainwindow.waiting");
    }

    /// <summary>
    /// 前回位置が現在の仮想デスクトップ内に見える場合だけ復元する。
    /// モニター構成変更などで画面外になった場合は、XAMLのCenterScreenへフォールバックする。
    /// </summary>
    private void RestoreMainWindowPosition()
    {
        WindowPosition? position = _settingsStore.LoadMainWindowPosition();
        if (position is null || !double.IsFinite(position.Left) || !double.IsFinite(position.Top))
        {
            return;
        }

        const double visibleMargin = 40;
        bool isVisible = position.Left + Width >= SystemParameters.VirtualScreenLeft + visibleMargin
            && position.Left <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - visibleMargin
            && position.Top + Height >= SystemParameters.VirtualScreenTop + visibleMargin
            && position.Top <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - visibleMargin;

        if (!isVisible)
        {
            return;
        }

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = position.Left;
        Top = position.Top;
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageEvents)
        {
            return;
        }

        string tag = (LanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "ja";
        AppLanguage language = tag == "en" ? AppLanguage.English : AppLanguage.Japanese;

        Strings.CurrentLanguage = language;
        ApplyLocalizedText();

        try
        {
            _settingsStore.SaveLanguage(language);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.language_save_failed", ex.Message);
        }
    }

    /// <summary>UIラベル・ボタン・コンボの選択肢テキストを現在の<see cref="Strings.CurrentLanguage"/>で再構築する。</summary>
    private void ApplyLocalizedText()
    {
        string? previousSourceTag = (SourceLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        string? previousTargetTag = (TargetLanguageCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        int previousProviderIndex = TranslationProviderCombo.SelectedIndex;
        int previousTranscriptionIndex = TranscriptionProviderCombo.SelectedIndex;
        string? previousWhisperModel = (WhisperModelCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        string? previousGroqModel = (GroqModelCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        string? previousGroqTranslationModel = (GroqTranslationModelCombo.SelectedItem as ComboBoxItem)?.Tag as string;

        PopulateLanguageCombo(SourceLanguageCombo, SourceLanguageOptions, previousSourceTag ?? "ja");
        PopulateLanguageCombo(TargetLanguageCombo, TargetLanguageOptions, previousTargetTag ?? "en");
        PopulateTranslationProviderCombo(previousProviderIndex);
        PopulateGroqTranslationModelCombo(previousGroqTranslationModel ?? GroqChatModelCatalog.DefaultModel);
        PopulateTranscriptionProviderCombo(previousTranscriptionIndex);
        PopulateWhisperModelCombo(previousWhisperModel ?? WhisperModelCatalog.DefaultModelId);
        PopulateGroqModelCombo(previousGroqModel ?? GroqTranscriptionProvider.DefaultModel);

        SourceLanguageLabel.Text = Strings.Get("mainwindow.label_source_language");
        TranslationLabel.Text = Strings.Get("mainwindow.label_translation");
        TargetLanguageLabel.Text = Strings.Get("mainwindow.label_target_language");
        DeepLApiKeyLabel.Text = Strings.Get("mainwindow.label_api_key_deepl");
        GeminiApiKeyLabel.Text = Strings.Get("mainwindow.label_api_key_gemini");
        GroqApiKeyLabel.Text = Strings.Get("mainwindow.label_api_key_groq");
        TranscriptionEngineLabel.Text = Strings.Get("mainwindow.label_transcription_engine");
        GroqModelLabel.Text = Strings.Get("mainwindow.label_groq_model");
        GroqTranslationModelLabel.Text = Strings.Get("mainwindow.label_groq_translation_model");
        GroqTranslationHintText.Text = Strings.Get("mainwindow.groq_translation_hint");
        TranslationGlossaryHeader.Text = Strings.Get("mainwindow.translation_glossary_header");
        TranslationGlossaryHintText.Text = Strings.Get("mainwindow.translation_glossary_hint");
        WhisperModelLabel.Text = Strings.Get("mainwindow.label_whisper_model");
        InitialPromptCheckBox.Content = Strings.Get("mainwindow.initial_prompt_enable");
        InitialPromptPlaceholder.Text = Strings.Get("mainwindow.initial_prompt_example");
        InitialPromptHintText.Text = Strings.Get("mainwindow.initial_prompt_hint");
        UpdateWhisperModelHint();

        ErrorDetailExpander.Header = Strings.Get("error_detail.title");
        CopyErrorButton.Content = Strings.Get("error_detail.copy");
        ClearErrorButton.Content = Strings.Get("error_detail.clear");

        foreach ((_, _, CheckBox show, _) in ApiKeyFields)
        {
            show.Content = Strings.Get("mainwindow.api_key_show");
        }

        SelectWindowButton.Content = Strings.Get("mainwindow.button_select_window");
        StartButton.Content = Strings.Get("mainwindow.button_start");
        StopButton.Content = Strings.Get("mainwindow.button_stop");
        DisplaySettingsButton.Content = Strings.Get("mainwindow.button_display_settings");

        SelectedWindowText.Text = _selectedWindow is null
            ? Strings.Get("mainwindow.no_window_selected")
            : Strings.Format("mainwindow.window_selected", _selectedWindow.ProcessName, _selectedWindow.Title);

        ChunkIntervalLabel.Text = Strings.Get("mainwindow.label_chunk_interval");
        UpdateChunkIntervalValueText();
        UpdateChunkIntervalForProvider();

        VadThresholdLabel.Text = Strings.Get("mainwindow.label_vad_threshold");
        VadThresholdHintText.Text = Strings.Get("mainwindow.vad_threshold_hint");
        UpdateVadThresholdValueText();
        UpdateSpeechCheckStatsText();
        UpdateGroqUsageText();

        ResetVadThresholdButton.Content = Strings.Format(
            "mainwindow.reset_to_default", AudioNormalizer.DefaultVadThresholdPercent);
        ResetVadThresholdButton.ToolTip = Strings.Get("mainwindow.reset_vad_threshold_tooltip");

        EndSilenceLabel.Text = Strings.Get("mainwindow.label_end_silence");
        EndSilenceHintText.Text = Strings.Get("mainwindow.end_silence_hint");
        UpdateEndSilenceValueText();
        ResetEndSilenceButton.Content = Strings.Format(
            "mainwindow.reset_to_default", AudioChunker.DefaultEndOfSpeechSilenceMillis);
        ResetEndSilenceButton.ToolTip = Strings.Get("mainwindow.reset_end_silence_tooltip");

        UpdateTitle();
    }

    private void UpdateChunkIntervalValueText() =>
        ChunkIntervalValueText.Text = Strings.Format("mainwindow.chunk_interval_value", (int)ChunkIntervalSlider.Value);

    /// <summary>
    /// Gemini選択中は無料枠のレート制限(10 RPM)を超えないよう、チャンク間隔の下限を8秒へ引き上げる。
    /// 保存済みの値が下限未満なら引き上げ、その値で保存し直す(ValueChanged経由)。
    /// </summary>
    private void UpdateChunkIntervalForProvider()
    {
        // XAML解析中はスライダーより後ろの要素がまだ生成されていないためガードする。
        if (ChunkIntervalSlider is null || ChunkIntervalHintText is null || ResetChunkIntervalButton is null)
        {
            return;
        }

        bool isGemini = TranslationProviderCombo.SelectedIndex == GeminiProviderIndex;
        ChunkIntervalSlider.Minimum = isGemini
            ? GeminiTranslationProvider.RateLimitChunkMillis / 1000.0
            : DefaultChunkIntervalMinimumSeconds;

        if (ChunkIntervalSlider.Value < ChunkIntervalSlider.Minimum)
        {
            ChunkIntervalSlider.Value = ChunkIntervalSlider.Minimum;
        }

        ChunkIntervalHintText.Text = Strings.Get(isGemini
            ? "mainwindow.chunk_interval_hint_gemini"
            : "mainwindow.chunk_interval_hint");

        double defaultSeconds = Math.Max(
            AudioChunker.DefaultChunkMillis / 1000.0,
            ChunkIntervalSlider.Minimum);
        ResetChunkIntervalButton.Content = Strings.Format("mainwindow.reset_to_default", (int)defaultSeconds);
        ResetChunkIntervalButton.ToolTip = Strings.Format("mainwindow.reset_chunk_interval_tooltip", (int)defaultSeconds);
    }

    private void UpdateVadThresholdValueText() =>
        VadThresholdValueText.Text = Strings.Format("mainwindow.vad_threshold_value", (int)VadThresholdSlider.Value);

    private void ChunkIntervalSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // InitializeComponent()のXAML解析中、SliderのMinimum設定でValueが強制変更された時点で
        // このイベントが発火するが、XAML上でスライダーより後に定義されているChunkIntervalValueTextは
        // まだ生成されていない(null)。ガードしないと起動時にNullReferenceExceptionでクラッシュする。
        if (ChunkIntervalValueText is null)
        {
            return;
        }

        UpdateChunkIntervalValueText();

        if (_suppressChunkIntervalEvents)
        {
            return;
        }

        _session?.UpdateChunkMillis((int)ChunkIntervalSlider.Value * 1000);

        try
        {
            _settingsStore.SaveChunkMillis((int)ChunkIntervalSlider.Value * 1000);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.chunk_interval_save_failed", ex.Message);
        }
    }

    private void VadThresholdSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // ChunkIntervalSliderと同様、XAML解析中のMinimum設定による発火に耐える必要がある
        // (未生成のVadThresholdValueTextに触れると起動時にNullReferenceExceptionで落ちる)。
        if (VadThresholdValueText is null)
        {
            return;
        }

        UpdateVadThresholdValueText();

        if (_suppressVadThresholdEvents)
        {
            return;
        }

        int thresholdPercent = (int)VadThresholdSlider.Value;

        // 実行中なら停止・再開始なしで次のサンプルから反映させる(小さい音声を拾いたい場面で
        // その場で調整できるようにするため)。
        _session?.UpdateVadThreshold(thresholdPercent);

        try
        {
            _settingsStore.SaveVadThresholdPercent(thresholdPercent);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.vad_threshold_save_failed", ex.Message);
        }
    }

    private void UpdateEndSilenceValueText()
    {
        double millis = EndSilenceSlider.Value;
        EndSilenceValueText.Text = millis <= 0
            ? Strings.Get("mainwindow.end_silence_value_disabled")
            : Strings.Format("mainwindow.end_silence_value", (int)millis);
    }

    private void EndSilenceSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // VadThresholdSliderと同様、XAML解析中のMinimum設定による発火に耐える必要がある
        // (未生成のEndSilenceValueTextに触れると起動時にNullReferenceExceptionで落ちる)。
        if (EndSilenceValueText is null)
        {
            return;
        }

        UpdateEndSilenceValueText();

        if (_suppressEndSilenceEvents)
        {
            return;
        }

        int millis = (int)EndSilenceSlider.Value;

        // 実行中なら停止・再開始なしで次のサンプルから反映させる
        // (発話が途切れたらすぐ出すか、文の区切りを優先するかをその場で比べられるようにするため)。
        _session?.UpdateEndOfSpeechSilence(millis);

        try
        {
            _settingsStore.SaveEndOfSpeechSilenceMillis(millis);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.end_silence_save_failed", ex.Message);
        }
    }

    private void ResetEndSilenceButton_Click(object sender, RoutedEventArgs e) =>
        EndSilenceSlider.Value = AudioChunker.DefaultEndOfSpeechSilenceMillis;

    private void ResetChunkIntervalButton_Click(object sender, RoutedEventArgs e) =>
        ChunkIntervalSlider.Value = Math.Max(
            AudioChunker.DefaultChunkMillis / 1000.0,
            ChunkIntervalSlider.Minimum);

    private void ResetVadThresholdButton_Click(object sender, RoutedEventArgs e) =>
        VadThresholdSlider.Value = AudioNormalizer.DefaultVadThresholdPercent;

    private static void PopulateLanguageCombo(ComboBox combo, (string Key, string Tag)[] options, string preserveTag)
    {
        combo.Items.Clear();
        foreach ((string key, string tag) in options)
        {
            combo.Items.Add(new ComboBoxItem { Content = Strings.Get(key), Tag = tag });
        }

        int index = Array.FindIndex(options, o => o.Tag == preserveTag);
        combo.SelectedIndex = index >= 0 ? index : 0;
    }

    private void PopulateTranslationProviderCombo(int preserveIndex)
    {
        TranslationProviderCombo.Items.Clear();
        foreach (string key in TranslationProviderKeys)
        {
            TranslationProviderCombo.Items.Add(new ComboBoxItem { Content = Strings.Get(key) });
        }

        TranslationProviderCombo.SelectedIndex = preserveIndex >= 0 && preserveIndex < TranslationProviderKeys.Length
            ? preserveIndex
            : 0;
    }

    /// <summary>Groq翻訳のモデル一覧を構築し、保存済みのモデルを選択する。</summary>
    private void PopulateGroqTranslationModelCombo(string preserveModel)
    {
        bool previousSuppress = _suppressTranslationSelectionEvents;
        _suppressTranslationSelectionEvents = true;
        try
        {
            GroqTranslationModelCombo.Items.Clear();
            foreach (GroqChatModelOption option in GroqChatModelCatalog.Options)
            {
                GroqTranslationModelCombo.Items.Add(new ComboBoxItem
                {
                    Content = GetGroqChatModelDisplayName(option.Id),
                    Tag = option.Id,
                });
            }

            string model = GroqChatModelCatalog.Resolve(preserveModel);
            int index = 0;
            for (int i = 0; i < GroqChatModelCatalog.Options.Count; i++)
            {
                if (string.Equals(GroqChatModelCatalog.Options[i].Id, model, StringComparison.Ordinal))
                {
                    index = i;
                    break;
                }
            }

            GroqTranslationModelCombo.SelectedIndex = index;
        }
        finally
        {
            _suppressTranslationSelectionEvents = previousSuppress;
        }
    }

    private static string GetGroqChatModelDisplayName(string modelId) => modelId switch
    {
        "openai/gpt-oss-20b" => Strings.Get("groq_chat_model.gpt_oss_20b"),
        "openai/gpt-oss-120b" => Strings.Get("groq_chat_model.gpt_oss_120b"),
        "qwen/qwen3.8-27b" => Strings.Get("groq_chat_model.qwen_38_27b"),
        _ => modelId,
    };

    private string GetSelectedGroqTranslationModel() =>
        (GroqTranslationModelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? GroqChatModelCatalog.DefaultModel;

    /// <summary>Groq翻訳のモデル変更を保存し、実行中なら次のチャンクから新しいモデルを使う。</summary>
    private void GroqTranslationModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTranslationSelectionEvents)
        {
            return;
        }

        SaveGroqTranslationModel();

        if (_session is null || TranslationProviderCombo.SelectedIndex != GroqTranslationProviderIndex)
        {
            return;
        }

        try
        {
            _translationProvider = CreateTranslationProvider();
            AttachTranslationUsageSource(_translationProvider);
            _session.UpdateTranslationProvider(_translationProvider);
        }
        catch (Exception ex)
        {
            StatusText.Text = Strings.Format("mainwindow.start_failed", ex.Message);
        }
    }

    private void SaveGroqTranslationModel()
    {
        if (_suppressTranslationSelectionEvents)
        {
            return;
        }

        try
        {
            _settingsStore.SaveGroqTranslationModel(GetSelectedGroqTranslationModel());
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.translation_model_save_failed", ex.Message);
        }
    }

    /// <summary>保存済みの翻訳用語集をUIへ復元する。</summary>
    private void RestoreTranslationGlossary()
    {
        _suppressGlossaryEvents = true;
        try
        {
            TranslationGlossaryTextBox.Text = _settingsStore.LoadTranslationGlossary();
        }
        finally
        {
            _suppressGlossaryEvents = false;
        }
    }

    private void TranslationGlossaryTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressGlossaryEvents)
        {
            return;
        }

        try
        {
            _settingsStore.SaveTranslationGlossary(TranslationGlossaryTextBox.Text);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.translation_glossary_save_failed", ex.Message);
        }
    }

    /// <summary>用語集の編集が終わったら、実行中のGroq/Gemini翻訳へ次のチャンクから反映する。</summary>
    private void TranslationGlossaryTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressGlossaryEvents || _session is null)
        {
            return;
        }

        int providerIndex = TranslationProviderCombo.SelectedIndex;
        if (providerIndex != GroqTranslationProviderIndex && providerIndex != GeminiProviderIndex)
        {
            return;
        }

        try
        {
            _translationProvider = CreateTranslationProvider();
            AttachTranslationUsageSource(_translationProvider);
            _session.UpdateTranslationProvider(_translationProvider);
            StatusText.Text = Strings.Get("mainwindow.translation_glossary_applied");
        }
        catch (Exception ex)
        {
            StatusText.Text = Strings.Format("mainwindow.start_failed", ex.Message);
        }
    }

    /// <summary>Groq翻訳選択時だけ、翻訳モデルと無料枠の注意を表示する。</summary>
    private void UpdateTranslationProviderPanels()
    {
        if (GroqTranslationModelPanel is null)
        {
            return;
        }

        Visibility visibility = TranslationProviderCombo.SelectedIndex == GroqTranslationProviderIndex
            ? Visibility.Visible
            : Visibility.Collapsed;
        GroqTranslationModelPanel.Visibility = visibility;
        GroqTranslationHintText.Visibility = visibility;
    }

    private void PopulateTranscriptionProviderCombo(int preserveIndex)
    {
        TranscriptionProviderCombo.Items.Clear();
        foreach (string key in TranscriptionProviderKeys)
        {
            TranscriptionProviderCombo.Items.Add(new ComboBoxItem { Content = Strings.Get(key) });
        }

        TranscriptionProviderCombo.SelectedIndex = preserveIndex >= 0 && preserveIndex < TranscriptionProviderKeys.Length
            ? preserveIndex
            : 0;
    }

    private void PopulateWhisperModelCombo(string preserveModel)
    {
        WhisperModelCombo.Items.Clear();
        foreach (WhisperModelOption option in WhisperModelCatalog.Options)
        {
            WhisperModelCombo.Items.Add(new ComboBoxItem { Content = GetWhisperModelDisplayName(option.Id), Tag = option.Id });
        }

        int index = WhisperModelCatalog.Options
            .Select((option, i) => (option, i))
            .Where(x => x.option.Id == preserveModel)
            .Select(x => x.i)
            .DefaultIfEmpty(0)
            .First();
        WhisperModelCombo.SelectedIndex = index;
        UpdateWhisperModelHint();
    }

    private void PopulateGroqModelCombo(string preserveModel)
    {
        GroqModelCombo.Items.Clear();
        foreach (string model in GroqTranscriptionProvider.SupportedModels)
        {
            GroqModelCombo.Items.Add(new ComboBoxItem { Content = GetGroqModelDisplayName(model), Tag = model });
        }

        int index = GroqTranscriptionProvider.SupportedModels.ToList().IndexOf(preserveModel);
        GroqModelCombo.SelectedIndex = index >= 0 ? index : 0;
    }

    /// <summary>保存済みのセレクター状態を復元する。不正な値は既定値へフォールバックする。</summary>
    private void RestoreTranslationSelections()
    {
        (string sourceLanguage, string targetLanguage, int providerIndex) = _settingsStore.LoadTranslationSelections();
        PopulateLanguageCombo(SourceLanguageCombo, SourceLanguageOptions, sourceLanguage);
        PopulateLanguageCombo(TargetLanguageCombo, TargetLanguageOptions, targetLanguage);
        PopulateTranslationProviderCombo(providerIndex);
        PopulateGroqTranslationModelCombo(_settingsStore.LoadGroqTranslationModel());
        RestoreTranslationGlossary();
        UpdateTranslationProviderPanels();
    }

    /// <summary>保存済みの認識エンジン・内蔵Whisperモデル・Groqモデルを復元する。</summary>
    private void RestoreTranscriptionSelections()
    {
        (int providerIndex, string whisperModel, string groqModel) = _settingsStore.LoadTranscriptionSelection();
        PopulateTranscriptionProviderCombo(providerIndex);
        PopulateWhisperModelCombo(whisperModel);
        PopulateGroqModelCombo(groqModel);
        RestoreInitialPrompt();
        UpdateTranscriptionPanels();
    }

    /// <summary>
    /// 内蔵Whisper選択時はモデル選択＋推奨GPUメモリ、Groq選択時はGroqモデルとAPIキー欄を表示する。
    /// どちらか一方のエンジン専用の設定だけを見せ、何を設定すればよいか一目で分かるようにする。
    /// </summary>
    private void UpdateTranscriptionPanels()
    {
        bool isGroq = TranscriptionProviderCombo.SelectedIndex == 1;
        Visibility whisperVisibility = isGroq ? Visibility.Collapsed : Visibility.Visible;
        Visibility groqVisibility = isGroq ? Visibility.Visible : Visibility.Collapsed;

        WhisperModelLabel.Visibility = whisperVisibility;
        WhisperModelCombo.Visibility = whisperVisibility;
        WhisperModelHintText.Visibility = whisperVisibility;
        InitialPromptPanel.Visibility = whisperVisibility;
        InitialPromptHintText.Visibility = whisperVisibility;

        GroqModelLabel.Visibility = groqVisibility;
        GroqModelCombo.Visibility = groqVisibility;
        GroqModelHintText.Visibility = groqVisibility;
        // Groqの翻訳を選んだ場合も、ASRと共通のGroq APIキー欄を表示する。
        bool showGroqApiKey = isGroq || TranslationProviderCombo.SelectedIndex == GroqTranslationProviderIndex;
        GroqApiKeyPanel.Visibility = showGroqApiKey ? Visibility.Visible : Visibility.Collapsed;

        UpdateWhisperModelHint();
        UpdateGroqModelHint();
        UpdateInitialPromptEnabledState();
    }

    /// <summary>選択中の内蔵Whisperモデルの推奨GPUメモリを1行で補足する。</summary>
    private void UpdateWhisperModelHint()
    {
        if (WhisperModelHintText is null || WhisperModelCombo is null)
        {
            return;
        }

        WhisperModelOption option = WhisperModelCatalog.Resolve(GetSelectedWhisperModel());
        double gigabytes = option.RecommendedVramMegabytes / 1024.0;
        WhisperModelHintText.Text = Strings.Format("whisper_model.vram_recommended", gigabytes.ToString("0.#"));
    }

    private static string GetWhisperModelDisplayName(string modelId) => modelId switch
    {
        "large-v3-turbo" => Strings.Get("whisper_model.large_v3_turbo_label"),
        "large-v3" => Strings.Get("whisper_model.large_v3_label"),
        "medium" => Strings.Get("whisper_model.medium_label"),
        "small" => Strings.Get("whisper_model.small_label"),
        _ => modelId,
    };

    private string GetSelectedWhisperModel() =>
        (WhisperModelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? WhisperModelCatalog.DefaultModelId;

    private void WhisperModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateWhisperModelHint();
        SaveTranscriptionSelection();
    }

    private void TranscriptionProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // InitializeComponent()中の発火や、まだパネルが生成されていないタイミングに耐える。
        if (GroqApiKeyPanel is null)
        {
            return;
        }

        UpdateTranscriptionPanels();
        SaveTranscriptionSelection();
    }

    private void GroqModelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateGroqModelHint();
        SaveTranscriptionSelection();
    }

    /// <summary>選択中のGroqモデルの用途を1行で補足する(高速/高精度の違いが分かるように)。</summary>
    private void UpdateGroqModelHint()
    {
        if (GroqModelHintText is null)
        {
            return;
        }

        GroqModelHintText.Text = GetSelectedGroqModel() switch
        {
            "whisper-large-v3" => Strings.Get("groq_model.large_hint"),
            _ => Strings.Get("groq_model.turbo_hint"),
        };
    }

    private static string GetGroqModelDisplayName(string model) => model switch
    {
        "whisper-large-v3-turbo" => Strings.Get("groq_model.turbo_label"),
        "whisper-large-v3" => Strings.Get("groq_model.large_label"),
        _ => model,
    };

    private string GetSelectedGroqModel() =>
        (GroqModelCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? GroqTranscriptionProvider.DefaultModel;

    private void SaveTranscriptionSelection()
    {
        if (_suppressTranscriptionSelectionEvents)
        {
            return;
        }

        try
        {
            _settingsStore.SaveTranscriptionSelection(
                TranscriptionProviderCombo.SelectedIndex,
                GetSelectedWhisperModel(),
                GetSelectedGroqModel());
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.transcription_save_failed", ex.Message);
        }
    }

    /// <summary>保存済みの初期プロンプト設定をUIへ復元する。</summary>
    private void RestoreInitialPrompt()
    {
        (bool enabled, string text) = _settingsStore.LoadInitialPrompt();
        InitialPromptCheckBox.IsChecked = enabled;
        InitialPromptTextBox.Text = text;
        UpdateInitialPromptEnabledState();
    }

    private void InitialPromptCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressTranscriptionSelectionEvents || InitialPromptCheckBox is null || InitialPromptTextBox is null)
        {
            return;
        }

        UpdateInitialPromptEnabledState();
        SaveInitialPrompt();
    }

    private void InitialPromptTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTranscriptionSelectionEvents || InitialPromptCheckBox is null)
        {
            return;
        }

        SaveInitialPrompt();
    }

    /// <summary>チェックが外れている間は入力欄を無効にする。</summary>
    private void UpdateInitialPromptEnabledState()
    {
        if (InitialPromptCheckBox is null || InitialPromptTextBox is null)
        {
            return;
        }

        InitialPromptTextBox.IsEnabled = InitialPromptCheckBox.IsChecked == true;
    }

    /// <summary>初期プロンプトの有効/無効とテキストを保存する。</summary>
    private void SaveInitialPrompt()
    {
        if (_suppressTranscriptionSelectionEvents || InitialPromptCheckBox is null || InitialPromptTextBox is null)
        {
            return;
        }

        try
        {
            _settingsStore.SaveInitialPrompt(
                InitialPromptCheckBox.IsChecked == true,
                InitialPromptTextBox.Text);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.initial_prompt_save_failed", ex.Message);
        }
    }

    private void UpdateTitle() => Title = _engineInfo is null
        ? "OmniAudio Translator"
        : Strings.Format("mainwindow.title_with_engine", _engineInfo);

    /// <summary>選択中の翻訳プロバイダに応じて、対応するAPIキー欄だけを表示する(どのキーを入れればよいか一目でわかるように)。</summary>
    private void TranslationProviderCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DeepLApiKeyPanel.Visibility = TranslationProviderCombo.SelectedIndex == 2 ? Visibility.Visible : Visibility.Collapsed;
        GeminiApiKeyPanel.Visibility = TranslationProviderCombo.SelectedIndex == GeminiProviderIndex ? Visibility.Visible : Visibility.Collapsed;
        UpdateTranslationProviderPanels();
        UpdateTranscriptionPanels();
        UpdateChunkIntervalForProvider();
        SaveTranslationSelections();

        if (_session is null)
        {
            return;
        }

        try
        {
            // 進行中のチャンクは従来プロバイダで完了させ、次チャンクから新しい選択を使う。
            _translationProvider = CreateTranslationProvider();
            AttachTranslationUsageSource(_translationProvider);
            _session.UpdateTranslationProvider(_translationProvider);
        }
        catch (Exception ex)
        {
            StatusText.Text = Strings.Format("mainwindow.start_failed", ex.Message);
        }
    }

    /// <summary>元言語・宛先言語の変更を保存し、実行中なら次の音声チャンクから反映する。</summary>
    private void TranslationLanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        SaveTranslationSelections();

        if (_session is not null)
        {
            _session.UpdateLanguages(
                GetSelectedLanguageCode(SourceLanguageCombo, "ja"),
                GetSelectedLanguageCode(TargetLanguageCombo, "en"));
        }
    }

    private void SaveTranslationSelections()
    {
        if (_suppressTranslationSelectionEvents)
        {
            return;
        }

        try
        {
            _settingsStore.SaveTranslationSelections(
                GetSelectedLanguageCode(SourceLanguageCombo, "ja"),
                GetSelectedLanguageCode(TargetLanguageCombo, "en"),
                TranslationProviderCombo.SelectedIndex);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.language_save_failed", ex.Message);
        }
    }

    private void SelectWindowButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new WindowPickerDialog(_settingsStore) { Owner = this };
            if (dialog.ShowDialog() == true && dialog.SelectedWindow is { } window)
            {
                _selectedWindow = window;
                SelectedWindowText.Text = Strings.Format("mainwindow.window_selected", window.ProcessName, window.Title);
                StartButton.IsEnabled = true;
                ApplyFollowSettingToOverlay();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = Strings.Format("mainwindow.window_select_error", ex);
        }
    }

    private async void StartButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedWindow is null)
        {
            return;
        }

        SelectWindowButton.IsEnabled = false;
        StartButton.IsEnabled = false;
        SetTranscriptionControlsEnabled(false);
        StatusText.Text = Strings.Get("mainwindow.preparing_model");

        try
        {
            var modelManager = new WhisperModelManager();

            if (TranscriptionProviderCombo.SelectedIndex == 1)
            {
                // Groq(クラウド)はモデルのダウンロード・GPUを使わないため、ローカルWhisperの準備をスキップする。
                StatusText.Text = Strings.Get("mainwindow.groq_preparing");
                string groqApiKey = RequireGroqApiKey();
                string groqModel = GetSelectedGroqModel();
                _transcriptionProvider = new GroqTranscriptionProvider(groqApiKey, groqModel);
                _engineInfo = $"Groq ({groqModel})";
            }
            else
            {
                string whisperModel = GetSelectedWhisperModel();
                string modelPath = await modelManager.EnsureModelAsync(whisperModel);
                string? initialPrompt = InitialPromptCheckBox.IsChecked == true
                    ? WhisperPrompt.Normalize(InitialPromptTextBox.Text)
                    : null;
                SaveInitialPrompt();
                var whisperProvider = new WhisperNetProvider(modelPath, initialPrompt: initialPrompt);
                _transcriptionProvider = whisperProvider;
                _engineInfo = $"{whisperModel} / {whisperProvider.RuntimeInfo}";
            }

            AttachTranscriptionUsageSource(_transcriptionProvider);
            _speechGate = await CreateSpeechGateAsync(modelManager);
            UpdateTitle();

            // 前回セッションの集計が残って見えないよう、開始時にこのセッションの値をリセットする。
            _speechStats = default;
            UpdateSpeechCheckStatsText();

            string sourceLanguage = GetSelectedLanguageCode(SourceLanguageCombo, "auto");
            string targetLanguage = GetSelectedLanguageCode(TargetLanguageCombo, "ja");
            _translationProvider = CreateTranslationProvider();
            AttachTranslationUsageSource(_translationProvider);

            var capture = new ProcessLoopbackCapture();
            var chunker = new AudioChunker(
                capture.SampleRate,
                capture.Channels,
                capture.BitsPerSample,
                (int)ChunkIntervalSlider.Value * 1000,
                (int)VadThresholdSlider.Value,
                (int)EndSilenceSlider.Value);
            _session = new TranslationSessionService(capture, chunker, _transcriptionProvider, _translationProvider, targetLanguage, sourceLanguage, _speechGate);
            _session.TranscriptReady += OnTranscriptReady;
            _session.StatusChanged += OnStatusChanged;
            _session.SpeechCheckStatsChanged += OnSpeechCheckStatsChanged;
            _session.WarningChanged += OnWarningChanged;
            _session.ErrorDetailRaised += OnErrorDetailRaised;

            _overlay = new OverlayWindow();
            _overlay.ApplySettings(_overlaySettings);
            _overlay.Show();
            ApplyFollowSettingToOverlay();

            await _session.StartAsync(_selectedWindow.ProcessId);

            StopButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = Strings.Format("mainwindow.start_failed", ex.Message);
            ErrorLog.Write("start", ex.Message, ex);
            AppendErrorDetail($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [start]{Environment.NewLine}{ex}");
            SelectWindowButton.IsEnabled = true;
            StartButton.IsEnabled = true;
            SetTranscriptionControlsEnabled(true);
        }
    }

    /// <summary>
    /// 効果音・BGMだけのチャンクをASRへ渡さないためのVADゲートを用意する。
    /// VADの準備に失敗しても字幕自体は止めたくないため、失敗時は詳細欄とログに残してゲート無しで続行する。
    /// </summary>
    private async Task<SileroSpeechGate?> CreateSpeechGateAsync(WhisperModelManager modelManager)
    {
        try
        {
            string vadModelPath = await modelManager.EnsureVadModelAsync();
            return new SileroSpeechGate(vadModelPath);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("vad", ex.Message, ex);
            AppendErrorDetail($"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [vad]{Environment.NewLine}{ex}");
            return null;
        }
    }

    /// <summary>
    /// 保存済みの追従設定と選択中ウィンドウをオーバーレイへ反映する。
    /// 実行中でない、追従OFF、対象HWNDが既に無効な場合はフェイルオープンで自由配置のままにする。
    /// </summary>
    private void ApplyFollowSettingToOverlay()
    {
        if (_overlay is null)
        {
            return;
        }

        if (!_settingsStore.LoadFollowSelectedWindow() || _selectedWindow is null)
        {
            _overlay.ClearFollowTarget();
            return;
        }

        // 無効なHWNDはOverlayWindow側で判定して追従を解除する。
        _overlay.SetFollowTarget(_selectedWindow.Hwnd);
    }

    private void StopButton_Click(object sender, RoutedEventArgs e)
    {
        AttachTranscriptionUsageSource(null);
        AttachTranslationUsageSource(null);
        _session?.Dispose();
        _session = null;
        (_transcriptionProvider as IDisposable)?.Dispose();
        _transcriptionProvider = null;
        (_translationProvider as IDisposable)?.Dispose();
        _translationProvider = null;
        _speechGate?.Dispose();
        _speechGate = null;
        _overlay?.Close();
        _overlay = null;
        _engineInfo = null;
        UpdateTitle();

        StatusText.Text = Strings.Get("mainwindow.stopped");
        SelectWindowButton.IsEnabled = true;
        StartButton.IsEnabled = _selectedWindow is not null;
        StopButton.IsEnabled = false;
        SetTranscriptionControlsEnabled(true);

        // 停止後は前回の回数を出したままにせず、待機中の説明へ戻す。
        _speechStats = default;
        UpdateSpeechCheckStatsText();
        OnWarningChanged(null);
    }

    /// <summary>実行中は認識エンジンとGroq設定を変更できないようにする(切替は停止→開始で行う)。</summary>
    private void SetTranscriptionControlsEnabled(bool enabled)
    {
        TranscriptionProviderCombo.IsEnabled = enabled;
        WhisperModelCombo.IsEnabled = enabled;
        GroqModelCombo.IsEnabled = enabled;
        InitialPromptCheckBox.IsEnabled = enabled;
        InitialPromptTextBox.IsEnabled = enabled && InitialPromptCheckBox.IsChecked == true;
        GroqApiKeyBox.IsEnabled = enabled;
        GroqApiKeyPlainBox.IsEnabled = enabled;
        GroqApiKeyShow.IsEnabled = enabled;
    }

    /// <summary>言語選択コンボの選択項目からTagに設定した言語コードを取得する。</summary>
    private static string GetSelectedLanguageCode(ComboBox combo, string fallback) =>
        (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? fallback;

    /// <summary>
    /// 選択中の翻訳プロバイダと、そのプロバイダ専用のAPIキー欄からインスタンスを生成する。
    /// プロバイダ未選択(「なし」)なら翻訳しない。Google翻訳（無料）はAPIキー不要。
    /// それ以外のプロバイダを選んだのにAPIキーが未入力の場合は、翻訳が効かないまま気付かれず認識結果だけが
    /// 表示され続ける事故を避けるため、ここで例外にして開始を止める(呼び出し元のtry-catchで表示される)。
    /// </summary>
    private ITranslationProvider? CreateTranslationProvider()
    {
        string glossary = TranslationGlossary.Normalize(TranslationGlossaryTextBox?.Text);
        return TranslationProviderCombo.SelectedIndex switch
        {
            0 => null,
            1 => new GoogleTranslateFreeProvider(),
            2 => new DeepLProvider(RequireApiKey(DeepLApiKeyBox)),
            3 => new OpenAiCompatibleTranslationProvider(
                OpenAiCompatibleTranslationProvider.GroqBaseUrl,
                GetSelectedGroqTranslationModel(),
                RequireGroqApiKey(),
                glossary: glossary),
            4 => new GeminiTranslationProvider(RequireApiKey(GeminiApiKeyBox), glossary: glossary),
            _ => null,
        };
    }

    private static string RequireApiKey(PasswordBox box)
    {
        string apiKey = box.Password.Trim();
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new InvalidOperationException(Strings.Get("mainwindow.translation_key_required"));
        }

        return apiKey;
    }

    private static string RequireGroqApiKey(PasswordBox box)
    {
        string apiKey = box.Password.Trim();
        if (string.IsNullOrEmpty(apiKey))
        {
            throw new InvalidOperationException(Strings.Get("mainwindow.groq_key_required"));
        }

        return apiKey;
    }

    private string RequireGroqApiKey() => RequireGroqApiKey(GroqApiKeyBox);

    /// <summary>APIキー欄(伏字/平文)とチェックボックスを種別ごとに束ねたもの。</summary>
    private (PasswordBox Masked, TextBox Plain, CheckBox Show, TranslationApiKeyKind Kind)[] ApiKeyFields =>
    [
        (DeepLApiKeyBox, DeepLApiKeyPlainBox, DeepLApiKeyShow, TranslationApiKeyKind.DeepL),
        (GeminiApiKeyBox, GeminiApiKeyPlainBox, GeminiApiKeyShow, TranslationApiKeyKind.Gemini),
        (GroqApiKeyBox, GroqApiKeyPlainBox, GroqApiKeyShow, TranslationApiKeyKind.Groq),
    ];

    /// <summary>保存済みAPIキーを復号して各入力欄へ復元する。</summary>
    private void LoadSavedApiKeys()
    {
        _suppressApiKeyEvents = true;
        try
        {
            foreach ((PasswordBox masked, TextBox plain, _, TranslationApiKeyKind kind) in ApiKeyFields)
            {
                string apiKey = _settingsStore.LoadApiKey(kind);
                masked.Password = apiKey;
                plain.Text = apiKey;
            }
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.api_key_load_failed", ex.Message);
        }
        finally
        {
            _suppressApiKeyEvents = false;
        }
    }

    /// <summary>伏字欄が編集されたら平文欄へ同期し、保護した上で保存する。</summary>
    private void ApiKeyBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (_suppressApiKeyEvents || sender is not PasswordBox masked)
        {
            return;
        }

        foreach ((PasswordBox m, TextBox plain, _, TranslationApiKeyKind kind) in ApiKeyFields)
        {
            if (!ReferenceEquals(m, masked))
            {
                continue;
            }

            _suppressApiKeyEvents = true;
            plain.Text = masked.Password;
            _suppressApiKeyEvents = false;
            SaveApiKey(kind, masked.Password);
            return;
        }
    }

    /// <summary>平文欄(表示中)が編集されたら伏字欄へ同期し、保護した上で保存する。</summary>
    private void ApiKeyPlainBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressApiKeyEvents || sender is not TextBox plain)
        {
            return;
        }

        foreach ((PasswordBox masked, TextBox p, _, TranslationApiKeyKind kind) in ApiKeyFields)
        {
            if (!ReferenceEquals(p, plain))
            {
                continue;
            }

            _suppressApiKeyEvents = true;
            masked.Password = plain.Text;
            _suppressApiKeyEvents = false;
            SaveApiKey(kind, plain.Text);
            return;
        }
    }

    private void SaveApiKey(TranslationApiKeyKind kind, string apiKey)
    {
        try
        {
            _settingsStore.SaveApiKey(kind, apiKey.Trim());
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.api_key_save_failed", ex.Message);
        }
    }

    /// <summary>「表示」チェックで伏字欄と平文欄を入れ替える(保存済みキーを後から確認できるように)。</summary>
    private void ApiKeyShow_Changed(object sender, RoutedEventArgs e)
    {
        foreach ((PasswordBox masked, TextBox plain, CheckBox show, _) in ApiKeyFields)
        {
            if (!ReferenceEquals(show, sender))
            {
                continue;
            }

            bool reveal = show.IsChecked == true;
            plain.Visibility = reveal ? Visibility.Visible : Visibility.Collapsed;
            masked.Visibility = reveal ? Visibility.Collapsed : Visibility.Visible;
            return;
        }
    }

    private void OnTranscriptReady(string sourceText, string? translatedText) => _overlay?.SetText(sourceText, translatedText);

    private void OnStatusChanged(string status) => Dispatcher.BeginInvoke(() =>
    {
        StatusText.Text = status;
        _overlay?.SetStatus(status);
    });

    /// <summary>
    /// 発話検出の集計をフッターへ反映する。スキップ時のステータス文言は次チャンクですぐ上書きされ
    /// 読めないため、回数と割合を常設行として残す。
    /// </summary>
    private void OnSpeechCheckStatsChanged(SpeechCheckStats stats) => Dispatcher.BeginInvoke(() =>
    {
        _speechStats = stats;
        UpdateSpeechCheckStatsText();
    });

    /// <summary>
    /// 利用者が対処すべき異常(レート制限・翻訳エラー)を、消えない色付き警告として表示する。
    /// ステータス欄の文言は次チャンクですぐ上書きされるため、フッター枠内に独立して出す。
    /// nullが届いたら解除する。
    /// </summary>
    private void OnWarningChanged(string? warning) => Dispatcher.BeginInvoke(() =>
    {
        WarningText.Text = warning ?? string.Empty;
        WarningText.Visibility = string.IsNullOrEmpty(warning) ? Visibility.Collapsed : Visibility.Visible;
    });

    /// <summary>
    /// フッターの発話検出表示を、状態(待機中・実行中・VAD無効)に応じて更新する。
    /// 実行中でないときは前回セッションの値ではなく説明文を出し、誤読を避ける。
    /// </summary>
    private void UpdateSpeechCheckStatsText()
    {
        SpeechCheckStatsText.Text = _session is not null && _speechGate is null
            ? Strings.Get("mainwindow.speech_stats_disabled")
            : _speechStats.Checked > 0
                ? Strings.Format("mainwindow.speech_stats", _speechStats.Checked, _speechStats.Skipped, _speechStats.SkippedPercent)
                : Strings.Get("mainwindow.speech_stats_idle");
    }

    /// <summary>Groqのレート制限ヘッダーをUIへ反映するため、翻訳プロバイダのイベントを付け替える。</summary>
    private void AttachTranslationUsageSource(ITranslationProvider? provider)
    {
        if (_translationUsageSource is not null)
        {
            _translationUsageSource.RateLimitUpdated -= OnTranslationRateLimitUpdated;
            _translationUsageSource.UsageUpdated -= OnTranslationUsageUpdated;
        }

        _translationUsageSource = provider as IGroqRateLimitSource;
        if (_translationUsageSource is not null)
        {
            _translationUsageSource.RateLimitUpdated += OnTranslationRateLimitUpdated;
            _translationUsageSource.UsageUpdated += OnTranslationUsageUpdated;
        }

        _translationUsage = _translationUsageSource?.LastRateLimit;
        _translationTokenUsage = _translationUsageSource?.SessionUsage ?? default;
        UpdateGroqUsageText();
    }

    /// <summary>Groq ASRのレート制限ヘッダーをUIへ反映するため、認識プロバイダのイベントを付け替える。</summary>
    private void AttachTranscriptionUsageSource(ITranscriptionProvider? provider)
    {
        if (_asrUsageSource is not null)
        {
            _asrUsageSource.RateLimitUpdated -= OnTranscriptionRateLimitUpdated;
            _asrUsageSource.UsageUpdated -= OnTranscriptionUsageUpdated;
        }

        _asrUsageSource = provider as IGroqRateLimitSource;
        if (_asrUsageSource is not null)
        {
            _asrUsageSource.RateLimitUpdated += OnTranscriptionRateLimitUpdated;
            _asrUsageSource.UsageUpdated += OnTranscriptionUsageUpdated;
        }

        _asrUsage = _asrUsageSource?.LastRateLimit;
        _asrTokenUsage = _asrUsageSource?.SessionUsage ?? default;
        UpdateGroqUsageText();
    }

    private void OnTranslationRateLimitUpdated(GroqRateLimitSnapshot snapshot) =>
        Dispatcher.InvokeAsync(() =>
        {
            _translationUsage = snapshot;
            UpdateGroqUsageText();
        });

    private void OnTranscriptionRateLimitUpdated(GroqRateLimitSnapshot snapshot) =>
        Dispatcher.InvokeAsync(() =>
        {
            _asrUsage = snapshot;
            UpdateGroqUsageText();
        });

    private void OnTranslationUsageUpdated(GroqTokenUsage usage) =>
        Dispatcher.InvokeAsync(() =>
        {
            _translationTokenUsage = usage;
            UpdateGroqUsageText();
        });

    private void OnTranscriptionUsageUpdated(GroqTokenUsage usage) =>
        Dispatcher.InvokeAsync(() =>
        {
            _asrTokenUsage = usage;
            UpdateGroqUsageText();
        });

    /// <summary>
    /// Groqの残りリクエスト/トークンと、このセッションの消費量をフッターに表示する。
    /// ASRと翻訳は別モデル・別クォータなので、両方Groqの場合は2行で出す。
    /// </summary>
    private void UpdateGroqUsageText()
    {
        if (GroqUsageText is null)
        {
            return;
        }

        var lines = new List<string>(2);
        if (FormatGroqUsage("mainwindow.groq_usage_translation", _translationUsage, _translationTokenUsage) is string translationLine)
        {
            lines.Add(translationLine);
        }

        if (FormatGroqUsage("mainwindow.groq_usage_asr", _asrUsage, _asrTokenUsage) is string asrLine)
        {
            lines.Add(asrLine);
        }

        GroqUsageText.Text = string.Join(Environment.NewLine, lines);
        GroqUsageText.Visibility = lines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static string? FormatGroqUsage(
        string key,
        GroqRateLimitSnapshot? snapshot,
        GroqTokenUsage usage)
    {
        if (snapshot is not GroqRateLimitSnapshot value
            || value.RemainingRequests is not int remaining
            || value.LimitRequests is not int limit)
        {
            return null;
        }

        string line = Strings.Format(key, remaining, limit, FormatGroqReset(value.ResetRequests));

        if (value.RemainingTokens is int remainingTokens && value.LimitTokens is int limitTokens)
        {
            line += "・" + Strings.Format(
                "mainwindow.groq_usage_tokens_remaining",
                remainingTokens,
                limitTokens);
        }

        if (usage.TotalTokens > 0)
        {
            line += " / " + Strings.Format(
                "mainwindow.groq_usage_tokens_consumed",
                usage.TotalTokens,
                usage.PromptTokens,
                usage.CompletionTokens);
        }
        else if (usage.AudioSeconds > 0)
        {
            line += " / " + Strings.Format(
                "mainwindow.groq_usage_audio_consumed",
                usage.AudioSeconds);
        }

        return line;
    }

    private static string FormatGroqReset(TimeSpan? reset)
    {
        if (reset is not TimeSpan value)
        {
            return "-";
        }

        if (value.TotalHours >= 1)
        {
            return $"{(int)value.TotalHours}h{value.Minutes}m";
        }

        if (value.TotalMinutes >= 1)
        {
            return $"{(int)value.TotalMinutes}m{value.Seconds}s";
        }

        return $"{Math.Max(0, value.Seconds)}s";
    }

    /// <summary>
    /// ASR/翻訳の詳細エラーをログへ残し、詳細欄へ追記して自動展開する。
    /// 429や401の原因をその場で確認できるようにするためのもの。
    /// </summary>
    private void OnErrorDetailRaised(string detail)
    {
        ErrorLog.Write("session", detail);
        AppendErrorDetail(detail);
    }

    private void AppendErrorDetail(string detail) => Dispatcher.BeginInvoke(() =>
    {
        if (!string.IsNullOrEmpty(ErrorDetailBox.Text))
        {
            ErrorDetailBox.AppendText(Environment.NewLine + Environment.NewLine);
        }

        ErrorDetailBox.AppendText(detail);
        ErrorDetailBox.ScrollToEnd();
        ErrorDetailExpander.Visibility = Visibility.Visible;
        ErrorDetailExpander.IsExpanded = true;
    });

    private void CopyErrorButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(ErrorDetailBox.Text))
        {
            return;
        }

        try
        {
            Clipboard.SetText(ErrorDetailBox.Text);
            StatusText.Text = Strings.Get("error_detail.copied");
        }
        catch (Exception ex)
        {
            StatusText.Text = Strings.Format("mainwindow.start_failed", ex.Message);
        }
    }

    private void ClearErrorButton_Click(object sender, RoutedEventArgs e)
    {
        ErrorDetailBox.Clear();
        ErrorDetailExpander.IsExpanded = false;
        ErrorDetailExpander.Visibility = Visibility.Collapsed;
    }

    private void DisplaySettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_displaySettingsWindow is null)
        {
            _displaySettingsWindow = new DisplaySettingsWindow(_overlaySettings.Clone()) { Owner = this };
            _displaySettingsWindow.SettingsChanged += OnOverlaySettingsChanged;
            _displaySettingsWindow.Closed += (_, _) => _displaySettingsWindow = null;
            _displaySettingsWindow.Show();
        }
        else
        {
            _displaySettingsWindow.Activate();
        }
    }

    private void OnOverlaySettingsChanged(OverlaySettings settings)
    {
        _overlaySettings = settings;
        _overlay?.ApplySettings(settings);

        try
        {
            _settingsStore.SaveOverlaySettings(settings);
        }
        catch (IOException ex)
        {
            StatusText.Text = Strings.Format("mainwindow.display_settings_save_failed", ex.Message);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Rect bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;

        try
        {
            _settingsStore.SaveMainWindowPosition(new WindowPosition { Left = bounds.Left, Top = bounds.Top });
        }
        catch (IOException)
        {
            // 終了時はエラー表示が間に合わないため、位置保存の失敗だけで終了を妨げない。
        }

        _session?.Dispose();
        (_transcriptionProvider as IDisposable)?.Dispose();
        (_translationProvider as IDisposable)?.Dispose();
        _speechGate?.Dispose();
        _overlay?.Close();
        _displaySettingsWindow?.Close();
        base.OnClosed(e);
    }
}
