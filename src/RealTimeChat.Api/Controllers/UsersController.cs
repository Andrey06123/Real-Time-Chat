using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Services;

namespace RealTimeChat.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/users")]
public sealed class UsersController(IUserService users) : ControllerBase
{
    [HttpGet("me")]
    public async Task<ActionResult<UserDto>> Me(CancellationToken ct)
        => Ok(await users.GetAsync(User.GetUserId(), ct));

    [HttpGet("search")]
    public async Task<ActionResult<IReadOnlyList<UserDto>>> Search([FromQuery] string? q, CancellationToken ct)
        => Ok(await users.SearchAsync(User.GetUserId(), q, ct));
}
