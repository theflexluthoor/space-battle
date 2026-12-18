using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

using SpaceBattle.BattleCore.Execution;
using SpaceBattle.Contracts.Identifiers;
using SpaceBattle.Contracts.Results;
using SpaceBattle.Rules.Scoping;

namespace SpaceBattle.App.Endpoint;

/// <summary>
/// Port defining per-client admission throttling for the incoming battle endpoint (LEC05, PRAC03).
/// </summary>
public interface IEndpointRateLimiter
{
    bool TryAcquire(string clientKey);
}

/// <summary>
/// Narrow DIP port resolving an O(1) <see cref="IMessageQueueWriter{TMessage}"/> for a given <see cref="SessionId"/> (LEC05, ISP).
/// </summary>
public interface ISessionQueueWriterResolver
{
    bool TryResolveWriter(SessionId sessionId, [NotNullWhen(true)] out IMessageQueueWriter<GameActorMessage>? writer);
}

/// <summary>
/// Narrow DIP port abstracting graceful server shutdown and snapshot capture for <see cref="BattleEndpointGateway"/>.
/// </summary>
public interface IServerShutdownCoordinator
{
    bool IsAcceptingUserMessages { get; }

    Task<ServerExecutionSnapshot> CaptureSnapshotAndShutdownAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Adapter bridging <see cref="BattleExecutionServer"/> to <see cref="IServerShutdownCoordinator"/> (Adapter + DIP).
/// </summary>
public sealed class BattleExecutionServerShutdownAdapter : IServerShutdownCoordinator
{
    private readonly BattleExecutionServer _server;

    public BattleExecutionServerShutdownAdapter(BattleExecutionServer server)
    {
        ArgumentNullException.ThrowIfNull(server);
        _server = server;
    }

    public bool IsAcceptingUserMessages => _server.IsAcceptingUserMessages;

    public Task<ServerExecutionSnapshot> CaptureSnapshotAndShutdownAsync(CancellationToken cancellationToken = default)
    {
        return _server.CaptureSnapshotAndShutdownAsync(cancellationToken);
    }
}

/// <summary>
/// Thread-safe sliding-window rate limiter backed by an injectable <see cref="TimeProvider"/>
/// with periodic eviction of idle client buckets.
/// </summary>
public sealed class SlidingWindowRateLimiter : IEndpointRateLimiter
{
    private const int EvictionCheckInterval = 256;

    private readonly int _maxRequestsPerWindow;
    private readonly TimeSpan _windowDuration;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, ClientWindowBucket> _buckets = new(StringComparer.Ordinal);
    private int _acquireCounter;

    public SlidingWindowRateLimiter(int maxRequestsPerWindow, TimeSpan windowDuration, TimeProvider timeProvider)
    {
        if (maxRequestsPerWindow <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRequestsPerWindow),
                maxRequestsPerWindow,
                "MaxRequestsPerWindow must be strictly positive.");
        }

        if (windowDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(windowDuration),
                windowDuration,
                "WindowDuration must be strictly positive.");
        }

        ArgumentNullException.ThrowIfNull(timeProvider);

        _maxRequestsPerWindow = maxRequestsPerWindow;
        _windowDuration = windowDuration;
        _timeProvider = timeProvider;
    }

    public bool TryAcquire(string clientKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientKey);

        DateTimeOffset nowUtc = _timeProvider.GetUtcNow();
        ClientWindowBucket bucket = _buckets.GetOrAdd(clientKey.Trim(), static _ => new ClientWindowBucket());
        bool acquired = bucket.TryRecord(nowUtc, _windowDuration, _maxRequestsPerWindow);

        if ((Interlocked.Increment(ref _acquireCounter) % EvictionCheckInterval) == 0)
        {
            EvictStaleBuckets(nowUtc - _windowDuration);
        }

        return acquired;
    }

    private void EvictStaleBuckets(DateTimeOffset cutoff)
    {
        foreach (KeyValuePair<string, ClientWindowBucket> pair in _buckets)
        {
            if (pair.Value.IsIdleSince(cutoff))
            {
                _ = _buckets.TryRemove(pair);
            }
        }
    }

    private sealed class ClientWindowBucket
    {
        private readonly Lock _lock = new();
        private readonly Queue<DateTimeOffset> _timestamps = new();
        private DateTimeOffset _lastSeenUtc = DateTimeOffset.MinValue;

        internal bool TryRecord(DateTimeOffset nowUtc, TimeSpan windowDuration, int limit)
        {
            DateTimeOffset cutoff = nowUtc - windowDuration;
            using (_lock.EnterScope())
            {
                while (_timestamps.Count > 0 && _timestamps.Peek() <= cutoff)
                {
                    _ = _timestamps.Dequeue();
                }

                _lastSeenUtc = nowUtc;
                if (_timestamps.Count >= limit)
                {
                    return false;
                }

                _timestamps.Enqueue(nowUtc);
                return true;
            }
        }

        internal bool IsIdleSince(DateTimeOffset cutoff)
        {
            using (_lock.EnterScope())
            {
                return _lastSeenUtc <= cutoff;
            }
        }
    }
}

/// <summary>
/// O(1) session routing table mapping <see cref="SessionId"/> to narrow <see cref="IMessageQueueWriter{TMessage}"/>
/// adapters (ISP + IoC-resolved routing strategy, LEC05).
/// </summary>
public sealed class SessionMessageRouter : ISessionQueueWriterResolver
{
    private readonly ConcurrentDictionary<SessionId, IMessageQueueWriter<GameActorMessage>> _routes = new();

    public int RouteCount => _routes.Count;

    public void RegisterRoute(SessionId sessionId, IMessageQueueWriter<GameActorMessage> writer)
    {
        if (sessionId.IsEmpty)
        {
            throw new ArgumentException("SessionId cannot be empty.", nameof(sessionId));
        }

        ArgumentNullException.ThrowIfNull(writer);
        _routes[sessionId] = writer;
    }

    public void UnregisterRoute(SessionId sessionId)
    {
        _ = _routes.TryRemove(sessionId, out _);
    }

    public bool TryResolveWriter(SessionId sessionId, [NotNullWhen(true)] out IMessageQueueWriter<GameActorMessage>? writer)
    {
        return _routes.TryGetValue(sessionId, out writer);
    }
}

/// <summary>
/// Narrow <see cref="IMessageQueueWriter{TMessage}"/> adapter forwarding routed endpoint messages into
/// a session's <see cref="BattleSessionExecutionProxy"/> (Adapter + ISP).
/// </summary>
public sealed class ProxyMessageQueueWriterAdapter : IMessageQueueWriter<GameActorMessage>
{
    private readonly BattleSessionExecutionProxy _proxy;
    private int _enqueuedCount;

    public ProxyMessageQueueWriterAdapter(BattleSessionExecutionProxy proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        _proxy = proxy;
    }

    public int Count => Volatile.Read(ref _enqueuedCount);

    public int Capacity => int.MaxValue;

    public bool TryEnqueue(GameActorMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        bool enqueued = _proxy.TryEnqueueMessage(message).IsSuccess;
        if (enqueued)
        {
            _ = Interlocked.Increment(ref _enqueuedCount);
        }

        return enqueued;
    }
}

/// <summary>
/// Immutable diagnostic counters exposed by <see cref="BattleEndpointGateway"/>.
/// </summary>
public readonly record struct EndpointMetricsSnapshot(
    long AcceptedUserMessages,
    long RejectedRateLimited,
    long RejectedShuttingDown,
    long RejectedUnrouted,
    long ControlCommandsProcessed);

/// <summary>
/// Gateway endpoint handling O(1) routing via IoC-resolved <see cref="ISessionQueueWriterResolver"/>,
/// per-client rate limiting, and graceful control-plane shutdown with JSON snapshot capture (LEC05, PRAC03, PRAC06).
/// </summary>
public sealed class BattleEndpointGateway
{
    public const string QueueResolverIoCKey = "Endpoint.SessionQueueResolver";

    private readonly ScopedRuleContainer _container;
    private readonly IEndpointRateLimiter _rateLimiter;
    private readonly IServerShutdownCoordinator _shutdownCoordinator;
    private int _acceptingUserMessages = 1;
    private long _acceptedUserMessages;
    private long _rejectedRateLimited;
    private long _rejectedShuttingDown;
    private long _rejectedUnrouted;
    private long _controlCommandsProcessed;

    public BattleEndpointGateway(
        ScopedRuleContainer container,
        IEndpointRateLimiter rateLimiter,
        IServerShutdownCoordinator shutdownCoordinator)
    {
        ArgumentNullException.ThrowIfNull(container);
        ArgumentNullException.ThrowIfNull(rateLimiter);
        ArgumentNullException.ThrowIfNull(shutdownCoordinator);

        _container = container;
        _rateLimiter = rateLimiter;
        _shutdownCoordinator = shutdownCoordinator;
    }

    public bool IsAcceptingUserMessages => Volatile.Read(ref _acceptingUserMessages) != 0;

    public EndpointMetricsSnapshot CaptureMetrics()
    {
        return new EndpointMetricsSnapshot(
            Volatile.Read(ref _acceptedUserMessages),
            Volatile.Read(ref _rejectedRateLimited),
            Volatile.Read(ref _rejectedShuttingDown),
            Volatile.Read(ref _rejectedUnrouted),
            Volatile.Read(ref _controlCommandsProcessed));
    }

    public DomainResult SubmitUserMessage(string clientKey, SessionId sessionId, GameActorMessage message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientKey);
        ArgumentNullException.ThrowIfNull(message);

        if (sessionId.IsEmpty)
        {
            _ = Interlocked.Increment(ref _rejectedUnrouted);
            return DomainResult.Failure("Endpoint.EmptySessionId", "SessionId cannot be empty.");
        }

        if (!IsAcceptingUserMessages || !_shutdownCoordinator.IsAcceptingUserMessages)
        {
            _ = Interlocked.Increment(ref _rejectedShuttingDown);
            return DomainResult.Failure(
                "Endpoint.ShuttingDown",
                "Endpoint is draining for graceful shutdown and rejects new user messages.");
        }

        if (!_rateLimiter.TryAcquire(clientKey))
        {
            _ = Interlocked.Increment(ref _rejectedRateLimited);
            return DomainResult.Failure(
                "Endpoint.RateLimitExceeded",
                $"Client '{clientKey}' exceeded the endpoint rate limit.");
        }

        DomainResult<ISessionQueueWriterResolver> resolverResult =
            _container.Resolve<ISessionQueueWriterResolver>(QueueResolverIoCKey);
        if (resolverResult.IsFailure)
        {
            _ = Interlocked.Increment(ref _rejectedUnrouted);
            return DomainResult.Failure(
                "Endpoint.RouterResolutionFailed",
                $"Failed to resolve endpoint router from IoC: {resolverResult.Error.Message}");
        }

        if (!resolverResult.Value.TryResolveWriter(sessionId, out IMessageQueueWriter<GameActorMessage>? writer))
        {
            _ = Interlocked.Increment(ref _rejectedUnrouted);
            return DomainResult.Failure(
                "Endpoint.SessionRouteNotFound",
                $"No route is registered for session '{sessionId}'.");
        }

        if (!writer.TryEnqueue(message))
        {
            _ = Interlocked.Increment(ref _rejectedShuttingDown);
            return DomainResult.Failure(
                "Endpoint.QueueUnavailable",
                $"Session '{sessionId}' queue could not accept the message.");
        }

        _ = Interlocked.Increment(ref _acceptedUserMessages);
        return DomainResult.Success();
    }

    public async Task<ServerExecutionSnapshot> ExecuteGracefulShutdownAndSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        _ = Interlocked.Exchange(ref _acceptingUserMessages, 0);
        _ = Interlocked.Increment(ref _controlCommandsProcessed);
        return await _shutdownCoordinator.CaptureSnapshotAndShutdownAsync(cancellationToken).ConfigureAwait(false);
    }
}
