namespace SnailPlayer.Core.Playback;

/// <summary>
/// The play order: a list of tracks, the current position, shuffle and repeat. Pure logic (no audio),
/// so the gapless "what comes next" decision is testable. Not thread-safe; owned by the playback service.
/// </summary>
public sealed class PlayQueue
{
    private readonly List<Track> _items = [];
    private List<int> _order = [];  // play order -> item index
    private int _pos = -1;          // index into _order
    private readonly Random _rng;

    public PlayQueue(int? seed = null) => _rng = seed is null ? new Random() : new Random(seed.Value);

    public IReadOnlyList<Track> Items => _items;
    public int CurrentIndex => _pos >= 0 && _pos < _order.Count ? _order[_pos] : -1;
    public Track? Current => CurrentIndex >= 0 ? _items[CurrentIndex] : null;
    public bool Shuffle { get; private set; }
    public RepeatMode Repeat { get; set; }

    /// <summary>The tracks in play order starting after the current one (for an "up next" list).</summary>
    public IEnumerable<Track> UpNext => _pos < 0 ? [] : _order.Skip(_pos + 1).Select(i => _items[i]);

    public event EventHandler? Changed;

    public void Replace(IEnumerable<Track> tracks, int startIndex = 0)
    {
        _items.Clear();
        _items.AddRange(tracks);
        Rebuild(Math.Clamp(startIndex, -1, _items.Count - 1));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Add(IEnumerable<Track> tracks)
    {
        var start = _items.Count;
        _items.AddRange(tracks);
        for (var i = start; i < _items.Count; i++) _order.Add(i);
        if (Shuffle) ShuffleTail(_pos + 1);
        if (_pos < 0 && _items.Count > 0) _pos = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Inserts right after the current track ("play next").</summary>
    public void InsertNext(IEnumerable<Track> tracks)
    {
        var list = tracks.ToList();
        var start = _items.Count;
        _items.AddRange(list);
        _order.InsertRange(_pos + 1, Enumerable.Range(start, list.Count));
        if (_pos < 0 && _items.Count > 0) _pos = 0;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void RemoveAt(int itemIndex)
    {
        if (itemIndex < 0 || itemIndex >= _items.Count) return;
        var cur = CurrentIndex;
        _items.RemoveAt(itemIndex);
        var at = _order.IndexOf(itemIndex);
        _order.RemoveAt(at);
        for (var i = 0; i < _order.Count; i++)
            if (_order[i] > itemIndex) _order[i]--;
        if (at < _pos) _pos--;
        else if (cur == itemIndex) _pos = Math.Min(_pos, _order.Count - 1);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Move(int from, int to)
    {
        if (from == to || from < 0 || to < 0 || from >= _items.Count || to >= _items.Count) return;
        var cur = Current;
        var t = _items[from];
        _items.RemoveAt(from);
        _items.Insert(to, t);
        Rebuild(cur is null ? -1 : _items.IndexOf(cur), keepShuffle: false);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetShuffle(bool on)
    {
        if (Shuffle == on) return;
        Shuffle = on;
        Rebuild(CurrentIndex);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void JumpTo(int itemIndex)
    {
        var at = _order.IndexOf(itemIndex);
        if (at >= 0) _pos = at;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>What plays after the current track ends naturally (gapless preload). Null at the end.</summary>
    public int PeekNext()
    {
        if (_order.Count == 0 || _pos < 0) return -1;
        if (Repeat == RepeatMode.One) return CurrentIndex;
        if (_pos + 1 < _order.Count) return _order[_pos + 1];
        return Repeat == RepeatMode.All ? _order[0] : -1;
    }

    /// <summary>Advances when the current track ended naturally. Returns false at the end of the queue.</summary>
    public bool AdvanceNatural()
    {
        var next = PeekNext();
        if (next < 0) return false;
        if (Repeat == RepeatMode.All && _pos + 1 >= _order.Count && Shuffle) ShuffleTail(0);
        _pos = Repeat == RepeatMode.One ? _pos : (_pos + 1) % _order.Count;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>"Next" button: like a natural advance, but repeat-one moves on.</summary>
    public bool Next()
    {
        if (_order.Count == 0) return false;
        if (_pos + 1 < _order.Count) _pos++;
        else if (Repeat != RepeatMode.Off) _pos = 0;
        else return false;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Previous()
    {
        if (_order.Count == 0) return false;
        if (_pos > 0) _pos--;
        else if (Repeat != RepeatMode.Off) _pos = _order.Count - 1;
        else return false;
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void Rebuild(int currentItem, bool keepShuffle = true)
    {
        _order = Enumerable.Range(0, _items.Count).ToList();
        _pos = currentItem;
        if (Shuffle && keepShuffle && _items.Count > 1)
        {
            // The current track stays first; the rest is shuffled after it.
            if (currentItem >= 0)
            {
                _order.Remove(currentItem);
                _order.Insert(0, currentItem);
                _pos = 0;
                ShuffleTail(1);
            }
            else
            {
                ShuffleTail(0);
            }
        }
    }

    private void ShuffleTail(int from)
    {
        for (var i = _order.Count - 1; i > from; i--)
        {
            var j = _rng.Next(from, i + 1);
            (_order[i], _order[j]) = (_order[j], _order[i]);
        }
    }
}
