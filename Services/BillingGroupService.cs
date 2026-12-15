using Kumburgaz.Web.Data;
using Kumburgaz.Web.Models;
using Microsoft.EntityFrameworkCore;

namespace Kumburgaz.Web.Services;

public class BillingGroupService(ApplicationDbContext db) : IBillingGroupService
{
    public Task<List<BillingGroup>> GetAllAsync()
    {
        return db.BillingGroups
            .AsNoTracking()
            .Include(x => x.DuesType)
            .Include(x => x.Units)
            .ThenInclude(x => x.Unit)
            .ThenInclude(x => x!.Block)
            .Include(x => x.Units)
            .ThenInclude(x => x.Unit)
            .ThenInclude(x => x!.CombinedUnitMembers)
            .ThenInclude(x => x.ComponentUnit)
            .ThenInclude(x => x!.Block)
            .OrderBy(x => x.Name)
            .ToListAsync();
    }

    public Task<BillingGroup?> GetByIdAsync(int id)
    {
        return db.BillingGroups
            .Include(x => x.DuesType)
            .Include(x => x.Units)
            .ThenInclude(x => x.Unit)
            .ThenInclude(x => x!.Block)
            .Include(x => x.Units)
            .ThenInclude(x => x.Unit)
            .ThenInclude(x => x!.CombinedUnitMembers)
            .ThenInclude(x => x.ComponentUnit)
            .ThenInclude(x => x!.Block)
            .FirstOrDefaultAsync(x => x.Id == id);
    }

    public async Task CreateOrUpdateAsync(BillingGroupFormViewModel model)
    {
        if (!PeriodHelper.IsValid(model.EffectiveStartPeriod) ||
            (!string.IsNullOrWhiteSpace(model.EffectiveEndPeriod) && !PeriodHelper.IsValid(model.EffectiveEndPeriod)))
        {
            throw new InvalidOperationException("Donem formati YYYY-YYYY olmali ve ikinci yil ilk yilin bir sonrasi olmali.");
        }

        if (model.SelectedUnitIds.Count == 0)
        {
            throw new InvalidOperationException("En az bir daire secilmelidir.");
        }

        var selectedUnitIds = model.SelectedUnitIds.Distinct().ToList();
        var activeSelectedUnitCount = await db.Units
            .CountAsync(x => selectedUnitIds.Contains(x.Id) && x.Active);

        if (activeSelectedUnitCount != selectedUnitIds.Count)
        {
            throw new InvalidOperationException("Aidat grubuna sadece aktif daireler eklenebilir.");
        }

        var effectiveEnd = string.IsNullOrWhiteSpace(model.EffectiveEndPeriod) ? null : model.EffectiveEndPeriod;
        if (model.Id.HasValue)
        {
            var group = await db.BillingGroups.Include(x => x.Units).FirstAsync(x => x.Id == model.Id.Value);
            group.Name = model.Name.Trim();
            group.DuesTypeId = model.DuesTypeId;
            group.EffectiveStartPeriod = model.EffectiveStartPeriod;
            group.EffectiveEndPeriod = effectiveEnd;
            group.Active = model.Active;
            // Mevcut grubun IsMerged bayrağını sabit false ile ezme.

            var selectedSet = selectedUnitIds.ToHashSet();
            var toRemove = group.Units
                .Where(x => !selectedSet.Contains(x.UnitId) || x.StartPeriod != model.EffectiveStartPeriod)
                .ToList();
            if (toRemove.Count > 0)
            {
                db.BillingGroupUnits.RemoveRange(toRemove);
            }

            var retained = group.Units.Except(toRemove).ToList();
            var retainedUnitIds = retained.Select(x => x.UnitId).ToHashSet();
            foreach (var item in retained)
            {
                item.EndPeriod = effectiveEnd;
            }

            foreach (var unitId in selectedUnitIds.Where(id => !retainedUnitIds.Contains(id)))
            {
                db.BillingGroupUnits.Add(new BillingGroupUnit
                {
                    BillingGroupId = group.Id,
                    UnitId = unitId,
                    StartPeriod = model.EffectiveStartPeriod,
                    EndPeriod = effectiveEnd
                });
            }

            await db.SaveChangesAsync();
            return;
        }

        var newGroup = new BillingGroup
        {
            Name = model.Name.Trim(),
            DuesTypeId = model.DuesTypeId,
            EffectiveStartPeriod = model.EffectiveStartPeriod,
            EffectiveEndPeriod = effectiveEnd,
            Active = model.Active,
            IsMerged = false,
            Units = selectedUnitIds.Select(unitId => new BillingGroupUnit
            {
                UnitId = unitId,
                StartPeriod = model.EffectiveStartPeriod,
                EndPeriod = effectiveEnd
            }).ToList()
        };
        db.BillingGroups.Add(newGroup);
        await db.SaveChangesAsync();
    }

    public async Task DeleteAsync(int id)
    {
        var group = await db.BillingGroups
            .Include(x => x.Units)
            .FirstOrDefaultAsync(x => x.Id == id);
        if (group is null)
        {
            return;
        }

        var hasInstallments = await db.DuesInstallments.AnyAsync(x => x.BillingGroupId == id);
        var hasCollections = await db.Collections.AnyAsync(x => x.BillingGroupId == id);

        if (hasInstallments || hasCollections)
        {
            throw new InvalidOperationException("Bu aidat grubunda borç veya tahsilat kaydı var. Önce ilişkili kayıtları silin.");
        }

        db.BillingGroupUnits.RemoveRange(group.Units);
        db.BillingGroups.Remove(group);
        await db.SaveChangesAsync();
    }
}
