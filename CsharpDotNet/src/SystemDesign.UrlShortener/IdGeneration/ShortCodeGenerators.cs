// =====================================================================================
// Two production-grade strategies for collision-free short codes (see DESIGN.md section 4).
// =====================================================================================

using SystemDesign.UrlShortener.ShortCodeEncoding;

namespace SystemDesign.UrlShortener.IdGeneration;

public interface IShortCodeGenerator
{
    string Strategy { get; }

    string NextCode();
}

/// <summary>
/// Central counter that hands out RANGES (blocks) of ids. In production this is a DB sequence,
/// "UPDATE counters SET next = next + @block RETURNING next", Redis INCRBY or ZooKeeper.
/// </summary>
public sealed class CentralRangeCoordinator
{
    private long _nextUnallocated = 1;

    public int RangesLeased { get; private set; }

    public (long Start, long EndExclusive) LeaseRange(int blockSize)
    {
        var end = Interlocked.Add(ref _nextUnallocated, blockSize);
        RangesLeased++;
        return (end - blockSize, end);
    }
}

/// <summary>
/// Strategy A (default): range-allocated counter + bijective scramble -> 7-char, non-sequential,
/// collision-free codes with NO database uniqueness check on the hot path.
/// </summary>
public sealed class RangeAllocatingCounterCodeGenerator(CentralRangeCoordinator coordinator, int blockSize = 1_000) : IShortCodeGenerator
{
    private const int CodeLength = 7;
    private static readonly ulong CodeSpace = (ulong)Math.Pow(62, CodeLength);  // 62^7

    // ~ golden ratio x 62^7, so consecutive ids land far apart in the code space. It must be
    // coprime with 62^7 (odd and not a multiple of 31) for the mapping to be a bijection.
    // This hides ordering from casual users; it is NOT cryptographic - use a keyed Feistel
    // permutation if codes must be unguessable against a determined attacker.
    private const ulong ScrambleMultiplier = 2_176_477_521_741;

    private readonly Lock _sync = new();
    private long _current;
    private long _endExclusive;

    public string Strategy => "range-counter";

    public string NextCode()
    {
        long id;
        lock (_sync)
        {
            if (_current >= _endExclusive)
            {
                (_current, _endExclusive) = coordinator.LeaseRange(blockSize); // one remote call per 1,000 codes
            }

            id = _current++;
        }

        // (id * P) mod 62^7 : neighbouring ids produce unrelated codes, still unique.
        var scrambled = (ulong)(((UInt128)(ulong)id * ScrambleMultiplier) % CodeSpace);
        return Base62Encoder.Encode(scrambled, CodeLength);
    }
}

/// <summary>
/// Strategy B: Twitter Snowflake - 64-bit, decentralised, time-ordered ids.
/// | 1 bit unused | 41 bits ms since custom epoch (~69 years) | 10 bits worker id | 12 bits sequence |
/// 4,096 ids per ms per worker, 1,024 workers. Codes are ~11 Base62 chars.
/// </summary>
public sealed class SnowflakeCodeGenerator : IShortCodeGenerator
{
    private const int WorkerIdBits = 10;
    private const int SequenceBits = 12;
    private const long MaxWorkerId = (1L << WorkerIdBits) - 1;
    private const long SequenceMask = (1L << SequenceBits) - 1;
    private static readonly DateTimeOffset Epoch = new(2024, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly long _workerId;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _sync = new();
    private long _lastTimestamp = -1;
    private long _sequence;

    public SnowflakeCodeGenerator(long workerId, TimeProvider timeProvider)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(workerId, MaxWorkerId);
        _workerId = workerId;
        _timeProvider = timeProvider;
    }

    public string Strategy => "snowflake";

    public string NextCode() => Base62Encoder.Encode((ulong)NextId());

    public long NextId()
    {
        lock (_sync)
        {
            var timestamp = CurrentMillis();
            if (timestamp < _lastTimestamp)
            {
                // Clock moved backwards (NTP adjustment): refuse rather than risk duplicates.
                throw new InvalidOperationException($"Clock moved backwards by {_lastTimestamp - timestamp} ms.");
            }

            if (timestamp == _lastTimestamp)
            {
                _sequence = (_sequence + 1) & SequenceMask;
                if (_sequence == 0)
                {
                    while ((timestamp = CurrentMillis()) <= _lastTimestamp)
                    {
                        Thread.SpinWait(10); // sequence exhausted for this ms - wait for the next one
                    }
                }
            }
            else
            {
                _sequence = 0;
            }

            _lastTimestamp = timestamp;
            return (timestamp << (WorkerIdBits + SequenceBits)) | (_workerId << SequenceBits) | _sequence;
        }
    }

    private long CurrentMillis() => (long)(_timeProvider.GetUtcNow() - Epoch).TotalMilliseconds;
}
