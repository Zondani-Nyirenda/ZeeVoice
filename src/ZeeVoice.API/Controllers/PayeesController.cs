using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ZeeVoice.API.Infrastructure;
using ZeeVoice.Application.MobileMoney;

namespace ZeeVoice.API.Controllers;

/// <summary>Recipients saved after successful transfers, used to resolve "send K50 to Mary". The user can remove any.</summary>
[ApiController]
[Authorize]
[Route("api/payees")]
public sealed class PayeesController(IPayeeService payees) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<PayeeDto>>> List(CancellationToken ct) => Ok(await payees.ListAsync(User.UserId(), ct));

    [HttpDelete("{id:guid}")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct) =>
        await payees.DeleteAsync(User.UserId(), id, ct) ? NoContent() : NotFound();
}
