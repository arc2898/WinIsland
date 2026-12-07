namespace WinIsland.Core;

/// <summary>Fixed-size history for sparklines. Add is O(1); <see cref="Snapshot"/> returns oldest to newest.</summary>
public sealed class RollingWindow
{
    private readonly double[] _buffer;
    private int _start, _count;

    public RollingWindow(int capacity)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _buffer = new double[capacity];
    }

    public int Capacity => _buffer.Length;
    public int Count => _count;

    public void Add(double value)
    {
        if (_count < _buffer.Length)
        {
            _buffer[(_start + _count) % _buffer.Length] = value;
            _count++;
        }
        else
        {
            _buffer[_start] = value;
            _start = (_start + 1) % _buffer.Length;
        }
    }

    public void Clear()
    {
        _start = 0;
        _count = 0;
    }

    public double[] Snapshot()
    {
        var result = new double[_count];
        for (int i = 0; i < _count; i++) result[i] = _buffer[(_start + i) % _buffer.Length];
        return result;
    }
}
