namespace OmniAudioTranslator.Core.Translation;

/// <summary>
/// 同じ翻訳リクエストを繰り返さないためのセッション内LRUキャッシュ。
/// ゲームの定型セリフなど同じ文が再登場したときにAPI呼び出しを省き、
/// レート制限中でも直前まで訳せていた文を表示できるようにする。
///
/// 原文がディスクに残らないよう永続化しない。プロバイダ・モデル・宛先言語が変わると
/// キーが変わるため、古い訳を誤って使い回すことはない。
/// </summary>
public sealed class TranslationCache
{
    /// <summary>既定の保持件数。字幕1行は数十文字なので、256件でも数十KB程度に収まる。</summary>
    public const int DefaultCapacity = 256;

    private readonly int _capacity;
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.Ordinal);
    private readonly LinkedList<Entry> _lru = new();
    private readonly object _sync = new();

    public TranslationCache(int capacity = DefaultCapacity)
    {
        if (capacity <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity), "capacity must be positive");
        }

        _capacity = capacity;
    }

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// キャッシュのキーを組み立てる。プロバイダ・宛先言語・原文のすべてが一致したときだけ同じ訳を使う。
    /// 原文は表記ゆれを吸収せず、そのまま使う（別の文に同じ訳を割り当てないため）。
    /// </summary>
    public static string CreateKey(string providerKey, string targetLanguage, string text) =>
        $"{providerKey}\n{targetLanguage}\n{text}";

    public bool TryGet(string key, out string translation)
    {
        lock (_sync)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
            {
                // 直近使った項目を先頭へ移す。
                _lru.Remove(node);
                _lru.AddFirst(node);
                translation = node.Value.Translation;
                return true;
            }
        }

        translation = string.Empty;
        return false;
    }

    public void Set(string key, string translation)
    {
        if (string.IsNullOrEmpty(translation))
        {
            return;
        }

        lock (_sync)
        {
            if (_entries.TryGetValue(key, out LinkedListNode<Entry>? existing))
            {
                existing.Value = new Entry(key, translation);
                _lru.Remove(existing);
                _lru.AddFirst(existing);
                return;
            }

            LinkedListNode<Entry> node = _lru.AddFirst(new Entry(key, translation));
            _entries[key] = node;

            while (_entries.Count > _capacity)
            {
                LinkedListNode<Entry>? last = _lru.Last;
                if (last is null)
                {
                    break;
                }

                _lru.RemoveLast();
                _entries.Remove(last.Value.Key);
            }
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _entries.Clear();
            _lru.Clear();
        }
    }

    private readonly record struct Entry(string Key, string Translation);
}
