using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Hephaestus.Services;

/// <summary>
/// GAME CLIENTS ON ONE PC TAKE TURNS PLANNING (2026-12-01; the user's roommate: hard shutdowns whenever two
/// clients learned a recipe at the same time - each planner took half the processor, then polished for
/// another 40 s at the same width). The turn is a file held open with no sharing: the system gives it
/// back when a client dies, whatever it was doing, and it belongs to no thread.
///
/// What it may and may not do: it only moves WHEN the planner works, never what it answers.
/// - Inside one client nothing waits: the turn is the client's, shared by all of its planning.
/// - A FIRST rotation (a craft is waiting for it) waits <see cref="UrgentWait"/> at most, then goes ahead
///   anyway - a craft never loses its rotation to another client (CraftSession gives up after 90 s).
/// - A deeper polish (nothing waits for it) lets a waiting first rotation in before it asks
///   (<see cref="Courtesy"/>), then waits its turn, <see cref="BackgroundWait"/> at most.
/// - The expert solver's tuning NEVER takes or waits for a turn: the craft in hand plays on it.
/// Fail-open: a turn file that cannot be used means everyone plans at once, as before.
/// </summary>
public sealed class PlanningTurn : IDisposable
{
    public static readonly TimeSpan UrgentWait = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan BackgroundWait = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan Courtesy = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    /// <summary>ERROR_SHARING_VIOLATION: somebody else holds the file - the one failure that means "wait".</summary>
    private const int SharingViolation = unchecked((int)0x80070020);

    private readonly string _path;
    private readonly TimeSpan _urgentWait;
    private readonly TimeSpan _backgroundWait;
    private readonly TimeSpan _courtesy;
    private readonly TimeSpan _poll;
    private readonly object _sync = new();
    private FileStream? _held;
    private int _users;
    private volatile bool _closed;
    private volatile string _status = "Idle — nothing has been planned yet.";

    /// <param name="path">The turn file; every client of this Windows user must name the same one. Tests pass their own.</param>
    public PlanningTurn(string? path = null, TimeSpan? urgentWait = null, TimeSpan? backgroundWait = null, TimeSpan? courtesy = null, TimeSpan? poll = null)
    {
        _path = path ?? Path.Combine(Path.GetTempPath(), "Hephaestus.planning.turn");
        _urgentWait = urgentWait ?? UrgentWait;
        _backgroundWait = backgroundWait ?? BackgroundWait;
        _courtesy = courtesy ?? Courtesy;
        _poll = poll ?? Poll;
    }

    /// <summary>What the turn is doing, or why it is idle.</summary>
    public string Status => _status;

    /// <summary>
    /// Blocks the calling (background) thread until this client has the turn, or has waited long enough.
    /// </summary>
    /// <param name="urgent">True = a craft is waiting for this work.</param>
    /// <returns>The turn, to dispose when the work is done; null = go ahead without it.</returns>
    public IDisposable? Take(bool urgent)
    {
        if (!urgent && !_closed)
            Thread.Sleep(_courtesy);

        var atMost = urgent ? _urgentWait : _backgroundWait;
        var clock = Stopwatch.StartNew();
        while (!_closed)
        {
            lock (_sync)
            {
                if (_held != null)
                {
                    _users++;
                    return new Lease(this);
                }

                try
                {
                    _held = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                    _users = 1;
                    _status = "This client has the turn.";
                    return new Lease(this);
                }
                catch (IOException ex) when (ex.HResult == SharingViolation)
                {
                    // Another client is planning.
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
                {
                    _status = $"Off — the turn file cannot be used ({ex.GetType().Name}): clients plan without taking turns.";
                    return null;
                }
            }

            if (clock.Elapsed >= atMost)
            {
                _status = $"Waited {clock.Elapsed.TotalSeconds:0} s for another game client, then went ahead beside it.";
                return null;
            }

            _status = urgent
                ? "Another game client is planning — a first rotation waits a moment for it."
                : "Another game client is planning — the deeper polish waits its turn.";
            Thread.Sleep(_poll);
        }

        return null;
    }

    /// <summary>Nobody waits any longer; a turn in use is given back when its work ends, as always.</summary>
    public void Dispose() => _closed = true;

    private void Release()
    {
        lock (_sync)
        {
            if (--_users > 0)
                return;

            _held?.Dispose();
            _held = null;
            _status = "Idle — the turn is free.";
        }
    }

    private sealed class Lease(PlanningTurn owner) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.Release();
        }
    }
}
