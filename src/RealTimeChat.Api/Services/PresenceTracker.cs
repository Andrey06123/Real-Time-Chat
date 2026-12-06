namespace RealTimeChat.Api.Services;

/// <summary>Tracks live SignalR connections per user. A user is online while at least one connection (tab) is open.</summary>
public interface IPresenceTracker
{
    /// <returns><c>true</c> if this is the user's first connection (they just came online).</returns>
    bool UserConnected(Guid userId, string connectionId);

    /// <returns><c>true</c> if this was the user's last connection (they just went offline).</returns>
    bool UserDisconnected(Guid userId, string connectionId);

    bool IsOnline(Guid userId);
    IReadOnlyCollection<string> GetConnections(Guid userId);
    IReadOnlyCollection<Guid> GetOnlineUsers();
}

public sealed class PresenceTracker : IPresenceTracker
{
    private readonly Dictionary<Guid, HashSet<string>> _connections = new();
    private readonly Lock _gate = new();

    public bool UserConnected(Guid userId, string connectionId)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(userId, out var set))
            {
                _connections[userId] = [connectionId];
                return true;
            }
            set.Add(connectionId);
            return false;
        }
    }

    public bool UserDisconnected(Guid userId, string connectionId)
    {
        lock (_gate)
        {
            if (!_connections.TryGetValue(userId, out var set)) return false;
            if (!set.Remove(connectionId)) return false;
            if (set.Count > 0) return false;
            _connections.Remove(userId);
            return true;
        }
    }

    public bool IsOnline(Guid userId)
    {
        lock (_gate) return _connections.ContainsKey(userId);
    }

    public IReadOnlyCollection<string> GetConnections(Guid userId)
    {
        lock (_gate) return _connections.TryGetValue(userId, out var set) ? set.ToArray() : [];
    }

    public IReadOnlyCollection<Guid> GetOnlineUsers()
    {
        lock (_gate) return _connections.Keys.ToArray();
    }
}
