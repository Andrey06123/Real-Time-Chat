namespace RealTimeChat.Api.Contracts;

public sealed record RegisterRequest(string Username, string Email, string Password);
public sealed record LoginRequest(string Username, string Password);
public sealed record UserDto(Guid Id, string Username, string? AvatarUrl, DateTimeOffset LastSeenAt, bool IsOnline);
public sealed record AuthResponse(string Token, DateTimeOffset ExpiresAt, UserDto User);
