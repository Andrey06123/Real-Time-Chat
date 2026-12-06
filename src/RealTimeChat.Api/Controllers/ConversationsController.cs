using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RealTimeChat.Api.Common;
using RealTimeChat.Api.Contracts;
using RealTimeChat.Api.Services;

namespace RealTimeChat.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/conversations")]
public sealed class ConversationsController(
    IConversationService conversations,
    IMessageService messages) : ControllerBase
{
    private Guid UserId => User.GetUserId();

    /// <summary>All conversations of the current user, with last message and unread count.</summary>
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<ConversationSummaryDto>>> GetAll(CancellationToken ct)
        => Ok(await conversations.GetForUserAsync(UserId, ct));

    /// <summary>Browse public rooms (joined or not).</summary>
    [HttpGet("public")]
    public async Task<ActionResult<IReadOnlyList<PublicRoomDto>>> GetPublic(CancellationToken ct)
        => Ok(await conversations.GetPublicRoomsAsync(UserId, ct));

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<ConversationDetailDto>> Get(Guid id, CancellationToken ct)
        => Ok(await conversations.GetDetailAsync(UserId, id, ct));

    [HttpPost]
    public async Task<ActionResult<ConversationSummaryDto>> Create(CreateRoomRequest request, CancellationToken ct)
    {
        var summary = await conversations.CreateRoomAsync(UserId, request, ct);
        return CreatedAtAction(nameof(Get), new { id = summary.Id }, summary);
    }

    [HttpPost("direct/{userId:guid}")]
    public async Task<ActionResult<ConversationSummaryDto>> Direct(Guid userId, CancellationToken ct)
    {
        var (summary, created) = await conversations.GetOrCreateDirectAsync(UserId, userId, ct);
        return created ? CreatedAtAction(nameof(Get), new { id = summary.Id }, summary) : Ok(summary);
    }

    [HttpPost("{id:guid}/join")]
    public async Task<ActionResult<ConversationSummaryDto>> Join(Guid id, CancellationToken ct)
    {
        await conversations.JoinAsync(UserId, id, ct);
        return Ok(await conversations.GetSummaryAsync(UserId, id, ct));
    }

    [HttpPost("{id:guid}/leave")]
    public async Task<IActionResult> Leave(Guid id, CancellationToken ct)
    {
        await conversations.LeaveAsync(UserId, id, ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/invite")]
    public async Task<ActionResult<IReadOnlyList<Guid>>> Invite(Guid id, InviteRequest request, CancellationToken ct)
        => Ok(await conversations.InviteAsync(UserId, id, request.UserIds, ct));

    [HttpDelete("{id:guid}/members/{userId:guid}")]
    public async Task<IActionResult> RemoveMember(Guid id, Guid userId, CancellationToken ct)
    {
        await conversations.RemoveMemberAsync(UserId, id, userId, ct);
        return NoContent();
    }

    /// <summary>Cursor-paginated history: pass the <c>nextCursor</c> of the previous page as <c>before</c>.</summary>
    [HttpGet("{id:guid}/messages")]
    public async Task<ActionResult<MessagePageDto>> GetMessages(
        Guid id, [FromQuery] long? before, [FromQuery] int limit = MessageService.DefaultPageSize, CancellationToken ct = default)
        => Ok(await messages.GetPageAsync(UserId, id, before, limit, ct));

    [HttpGet("{id:guid}/messages/search")]
    public async Task<ActionResult<IReadOnlyList<MessageDto>>> SearchMessages(Guid id, [FromQuery] string? q, CancellationToken ct)
        => Ok(await messages.SearchAsync(UserId, id, q, ct));
}
