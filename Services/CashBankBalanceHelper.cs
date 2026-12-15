using Kumburgaz.Web.Data;
using Kumburgaz.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Kumburgaz.Web.Services;

/// <summary>
/// Kasa/banka bakiye listesi. Masaustu CashBankController.Index ile mobil KasaBankaController
/// AYNI kaynagi kullansin diye buraya cikarildi (rakamlarin birebir eslesmesi icin).
/// </summary>
public static class CashBankBalanceHelper
{
    public static async Task<List<CashBankListItemViewModel>> BuildAsync(ApplicationDbContext db)
    {
        var collections = await db.Collections
            .GroupBy(x => new { x.CashBoxId, x.BankAccountId })
            .Select(g => new { g.Key.CashBoxId, g.Key.BankAccountId, Amount = g.Sum(x => x.Amount) })
            .ToListAsync();

        var ledgerTotals = await db.LedgerTransactions
            .Select(x => new
            {
                x.CashBoxId,
                x.BankAccountId,
                Amount = (x.IsTransfer ? x.TransferIsIncoming
                    : x.IncomeExpenseCategory != null && x.IncomeExpenseCategory.Type == CategoryTypeHelper.Gelir)
                    ? x.Amount : -x.Amount
            })
            .GroupBy(x => new { x.CashBoxId, x.BankAccountId })
            .Select(g => new { g.Key.CashBoxId, g.Key.BankAccountId, Amount = g.Sum(x => x.Amount) })
            .ToListAsync();

        var collectionCashTotals = collections.ToLookup(x => x.CashBoxId, x => x.Amount);
        var collectionBankTotals = collections.ToLookup(x => x.BankAccountId, x => x.Amount);
        var ledgerCashTotals = ledgerTotals.ToLookup(x => x.CashBoxId, x => x.Amount);
        var ledgerBankTotals = ledgerTotals.ToLookup(x => x.BankAccountId, x => x.Amount);

        var cashBoxes = await db.CashBoxes
            .AsNoTracking()
            .Where(x => x.Active)
            .OrderBy(x => x.Name)
            .ToListAsync();

        var bankAccounts = await db.BankAccounts
            .AsNoTracking()
            .Where(x => x.Active)
            .OrderBy(x => x.Name)
            .ThenBy(x => x.Branch)
            .ToListAsync();

        var items = new List<CashBankListItemViewModel>();
        items.AddRange(cashBoxes.Select(x => new CashBankListItemViewModel
        {
            Id = x.Id,
            Type = "cash",
            Name = x.Name,
            Balance = x.OpeningBalance
                + collectionCashTotals[x.Id].Sum()
                + ledgerCashTotals[x.Id].Sum()
        }));
        items.AddRange(bankAccounts.Select(x => new CashBankListItemViewModel
        {
            Id = x.Id,
            Type = "bank",
            Name = string.IsNullOrWhiteSpace(x.Branch) ? x.Name : $"{x.Name} - {x.Branch}",
            Detail = x.Iban,
            Balance = x.OpeningBalance
                + collectionBankTotals[x.Id].Sum()
                + ledgerBankTotals[x.Id].Sum()
        }));

        return items.OrderByDescending(x => x.Type == "bank").ThenBy(x => x.Name).ToList();
    }
}
