using Kumburgaz.Web.Models;
using Microsoft.AspNetCore.Identity;

namespace Kumburgaz.Web.Services;

/// <summary>
/// Sakin (Malik/Kiracı) hesaplarının 5 haneli sayısal PIN kullanmasına izin verirken,
/// yönetici ve personel hesapları için en az 8 karakterli, harf ve rakam içeren şifre zorunlu tutar.
/// </summary>
public sealed class RoleAwarePasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const int StaffMinLength = 8;

    public async Task<IdentityResult> ValidateAsync(
        UserManager<ApplicationUser> manager,
        ApplicationUser user,
        string? password)
    {
        var value = password ?? string.Empty;

        if (await IsResidentUserAsync(manager, user))
        {
            if (IsFiveDigitPin(value) || IsStrongStaffPassword(value))
            {
                return IdentityResult.Success;
            }

            return IdentityResult.Failed(new IdentityError
            {
                Code = "InvalidResidentPin",
                Description = "Sakin PIN kodu 5 haneli rakamlardan oluşmalıdır."
            });
        }

        var errors = new List<IdentityError>();
        if (value.Length < StaffMinLength)
        {
            errors.Add(new IdentityError
            {
                Code = "PasswordTooShort",
                Description = $"Yönetim ve personel şifreleri en az {StaffMinLength} karakter olmalıdır."
            });
        }

        if (!value.Any(char.IsLetter))
        {
            errors.Add(new IdentityError
            {
                Code = "PasswordRequiresLetter",
                Description = "Şifre en az bir harf içermelidir."
            });
        }

        if (!value.Any(char.IsDigit))
        {
            errors.Add(new IdentityError
            {
                Code = "PasswordRequiresDigit",
                Description = "Şifre en az bir rakam içermelidir."
            });
        }

        return errors.Count == 0
            ? IdentityResult.Success
            : IdentityResult.Failed([.. errors]);
    }

    private static async Task<bool> IsResidentUserAsync(UserManager<ApplicationUser> manager, ApplicationUser user)
    {
        if (user.AccountId.HasValue
            && string.Equals(user.UserName, user.AccountId.Value.ToString(), StringComparison.Ordinal)
            && string.Equals(user.Email, $"acc-{user.AccountId.Value}@kumburgaz.local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(user.Id) && await manager.FindByIdAsync(user.Id) is not null)
        {
            return await manager.IsInRoleAsync(user, AppRoles.Sakin);
        }

        return false;
    }

    private static bool IsFiveDigitPin(string value)
        => value.Length == 5 && value.All(char.IsAsciiDigit);

    private static bool IsStrongStaffPassword(string value)
        => value.Length >= StaffMinLength && value.Any(char.IsLetter) && value.Any(char.IsDigit);
}
