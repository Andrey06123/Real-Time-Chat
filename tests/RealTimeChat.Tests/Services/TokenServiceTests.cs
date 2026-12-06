using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using RealTimeChat.Api.Domain;
using RealTimeChat.Tests.Infrastructure;

namespace RealTimeChat.Tests.Services;

public class TokenServiceTests : IDisposable
{
    private readonly TestFixture _f = new();
    public void Dispose() => _f.Dispose();

    [Fact]
    public void CreateToken_contains_identity_claims_and_expiry()
    {
        var user = new User { Username = "alice" };

        var (token, expires) = _f.Tokens.CreateToken(user);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(token);

        Assert.Equal(user.Id.ToString(), jwt.Subject);
        Assert.Equal("alice", jwt.Claims.Single(c => c.Type == ClaimTypes.Name).Value);
        Assert.Equal(user.Id.ToString(), jwt.Claims.Single(c => c.Type == ClaimTypes.NameIdentifier).Value);
        Assert.Equal("test", jwt.Issuer);
        Assert.Equal(_f.Clock.GetUtcNow().AddMinutes(60), expires);
    }
}
