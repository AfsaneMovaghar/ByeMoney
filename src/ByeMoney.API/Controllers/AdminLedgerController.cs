using ByeMoney.Application.Modules.Wallet.Queries.GetAdminLedgerTransactions;
using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using ByeMoney.Domain.Modules.Identity.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Controllers;

[ApiController]
[Route("api/admin/ledger")]
[Authorize(Policy = PolicyNames.RequireWalletView)]
public sealed class AdminLedgerController(ISender sender) : ControllerBase
{
    [HttpGet("transactions")]
    [ProducesResponseType(typeof(WalletTransactionPage<AdminLedgerTransactionItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<WalletTransactionPage<AdminLedgerTransactionItem>>> GetTransactions(
        [FromQuery] AdminLedgerTransactionsFilter filter, CancellationToken ct)
    {
        var response = await sender.Send(new GetAdminLedgerTransactionsQuery(filter), ct);
        return Ok(response);
    }
}
