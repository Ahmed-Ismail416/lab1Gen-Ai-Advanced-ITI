using ChatWithFiles.API.Contracts;
using ChatWithFiles.Application.Interfaces;
using Microsoft.AspNetCore.Mvc;

namespace ChatWithFiles.API.Controllers;

[ApiController]
[Route("api/[controller]")]
public sealed class ChatController : ControllerBase
{
    private readonly IChatService _chatService;

    public ChatController(IChatService chatService)
    {
        _chatService = chatService;
    }

    [HttpPost]
    [ProducesResponseType(typeof(ChatResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ChatResponse>> Chat([FromBody] ChatRequest request, CancellationToken cancellationToken)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Question))
        {
            return BadRequest("Question is required.");
        }

        var topK = request.TopK <= 0 ? 3 : Math.Min(request.TopK, 10);
        var result = await _chatService.AskAsync(request.Question, topK, cancellationToken);

        return Ok(new ChatResponse(result.Answer, result.Sources));
    }
}
