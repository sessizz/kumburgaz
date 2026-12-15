using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Kumburgaz.Web.Areas.Identity.Pages.Account;
using Kumburgaz.Web.Controllers;
using Kumburgaz.Web.Data;
using Kumburgaz.Web.Models;
using Kumburgaz.Web.Services;
using Kumburgaz.Web.Tests.Integration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using MobileGiderController = Kumburgaz.Web.Areas.Mobile.Controllers.GiderController;

namespace Kumburgaz.Web.Tests;

public class P0SecurityAndIntegrityTests
{
    [Theory]
    [InlineData("12345")]
    [InlineData("12345678")]
    [InlineData("abcdefgh")]
    [InlineData("abc123")]
    public async Task Staff_password_validator_rejects_weak_or_pin_passwords(string weakPassword)
    {
        await using var db = CreateInMemoryDb();
        var userManager = CreateUserManagerWithRoleValidator(db);
        var validator = new RoleAwarePasswordValidator();
        var staffUser = new ApplicationUser { UserName = "muhasebe1", Email = "muhasebe1@site.com" };

        var result = await validator.ValidateAsync(userManager, staffUser, weakPassword);

        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task Role_aware_password_validator_allows_5_digit_pin_only_for_resident()
    {
        await using var db = CreateInMemoryDb();
        db.Roles.Add(new IdentityRole(AppRoles.Sakin) { NormalizedName = AppRoles.Sakin.ToUpperInvariant() });
        await db.SaveChangesAsync();

        var userManager = CreateUserManagerWithRoleValidator(db);
        var validator = new RoleAwarePasswordValidator();

        var resident = new ApplicationUser
        {
            UserName = "42",
            Email = "acc-42@kumburgaz.local",
            AccountId = 42
        };

        Assert.True((await validator.ValidateAsync(userManager, resident, "48291")).Succeeded);
        Assert.False((await validator.ValidateAsync(userManager, resident, "abcde")).Succeeded);
        Assert.False((await validator.ValidateAsync(userManager, resident, "1234")).Succeeded);

        var staff = new ApplicationUser { UserName = "yonetici", Email = "yonetici@site.com" };
        Assert.True((await validator.ValidateAsync(userManager, staff, "GucluSifre99")).Succeeded);
    }

    [Fact]
    public async Task MigratePlaintextPinsAsync_encrypts_legacy_plaintext_pins_and_preserves_reveal()
    {
        await using var db = CreateInMemoryDb();
        var userManager = CreateUserManagerWithRoleValidator(db);
        var dp = new EphemeralDataProtectionProvider();
        var service = new ResidentAccountService(db, userManager, dp);

        var account = new Account
        {
            Name = "Eski Malik",
            AccountType = AccountType.Owner,
            MobilePassword = "67890",
            Active = true
        };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();

        await service.MigratePlaintextPinsAsync();

        var reloaded = await db.Accounts.AsNoTracking().SingleAsync(x => x.Id == account.Id);
        Assert.NotNull(reloaded.MobilePassword);
        Assert.StartsWith(ResidentAccountService.ProtectedPinPrefix, reloaded.MobilePassword!);
        Assert.NotEqual("67890", reloaded.MobilePassword);
        Assert.Equal("67890", service.RevealPin(reloaded.MobilePassword));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc123", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/abc", true)]
    [InlineData("https://web.push.apple.com/Qabc123", true)]
    [InlineData("https://db5p.notify.windows.com/w/?token=xyz", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc123", false)]
    [InlineData("https://169.254.169.254/latest/meta-data/", false)]
    [InlineData("https://127.0.0.1/internal", false)]
    [InlineData("https://localhost:8080/health", false)]
    [InlineData("https://fcm.googleapis.com:8443/fcm/send/abc", false)]
    [InlineData("https://user:pass@fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://evil.example.com/push", false)]
    public void PushEndpointValidator_blocks_ssrf_and_allows_trusted_push_hosts(string endpoint, bool expected)
    {
        Assert.Equal(expected, PushEndpointValidator.IsValid(endpoint));
    }

    [Fact]
    public async Task ImageAttachmentService_rejects_oversized_pixel_dimensions_before_full_allocation()
    {
        var bombPngBytes = BuildMinimalOversizedPngHeader(width: 15_000, height: 15_000);
        await using var stream = new MemoryStream(bombPngBytes);
        var formFile = new FormFile(stream, 0, bombPngBytes.Length, "file", "bomb.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };

        var service = new ImageAttachmentService();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CompressAsync(formFile));
        Assert.Contains("piksel", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Ledger_and_mobile_gider_attachment_endpoints_reject_document_attachments()
    {
        await using var db = CreateInMemoryDb();
        var category = new IncomeExpenseCategory { Name = "Bakim", Type = CategoryTypeHelper.Gider, Active = true };
        var block = new Block { SiteId = 1, Name = "A Blok" };
        var unit = new Unit { Block = block, UnitNo = "1", Active = true };
        var account = new Account { Name = "Malik", AccountType = AccountType.Owner, Active = true };
        db.AddRange(category, block, unit, account);
        await db.SaveChangesAsync();

        db.UnitAccounts.Add(new UnitAccount { UnitId = unit.Id, AccountId = account.Id, Role = UnitAccountRole.Owner, Active = true });
        var ledger = new LedgerTransaction
        {
            Date = DateTime.UtcNow,
            IncomeExpenseCategoryId = category.Id,
            Amount = 500m,
            PaymentChannel = PaymentChannel.Cash
        };
        var document = new DocumentRecord { Title = "Gizli Sozlesme", Category = "Sozlesme" };
        db.AddRange(ledger, document);
        await db.SaveChangesAsync();

        db.MahsupIslemleri.Add(new MahsupIslem
        {
            CollectionId = 1,
            LedgerTransactionId = ledger.Id,
            UnitId = unit.Id
        });

        // DocumentRecord.Id ile LedgerTransactionId çakışsa bile EntityType="DocumentRecord" eki sızmamalı.
        var docAttachment = new Attachment
        {
            EntityType = nameof(DocumentRecord),
            EntityId = ledger.Id,
            FileName = "gizli.pdf",
            ContentType = "application/pdf",
            ByteSize = 4,
            Content = [1, 2, 3, 4]
        };
        var ledgerAttachment = new Attachment
        {
            EntityType = nameof(LedgerTransaction),
            EntityId = ledger.Id,
            FileName = "fis.jpg",
            ContentType = "image/jpeg",
            ByteSize = 3,
            Content = [9, 8, 7]
        };
        db.Attachments.AddRange(docAttachment, ledgerAttachment);
        await db.SaveChangesAsync();

        var ledgerController = new LedgerController(
            db,
            new ImportBatchService(db, new HttpContextAccessor()),
            new ImageAttachmentService(),
            new DocumentFileService(),
            new CaptureSessionService(),
            new LedgerEntryService(db));
        Assert.IsType<NotFoundResult>(await ledgerController.Ek(docAttachment.Id));
        Assert.IsType<FileContentResult>(await ledgerController.Ek(ledgerAttachment.Id));

        var scope = new MobileScopeService(db);
        var permissionService = new PermissionService(db, new MemoryCache(new MemoryCacheOptions()));
        var mobileController = new MobileGiderController(db, scope, null!, new ImageAttachmentService(), permissionService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, "u-sakin"),
                        new Claim(ClaimTypes.Role, AppRoles.Sakin),
                        new Claim(ApplicationUserClaimsPrincipalFactory.AccountIdClaimType, account.Id.ToString())
                    ], "Identity.Application"))
                }
            }
        };

        Assert.IsType<NotFoundResult>(await mobileController.Ek(docAttachment.Id));
        Assert.IsType<FileContentResult>(await mobileController.Ek(ledgerAttachment.Id));
        Assert.IsType<ForbidResult>(await mobileController.Yeni());
    }

    [Fact]
    public async Task CashBank_DeleteTransaction_blocks_single_leg_deletion_of_mahsup()
    {
        await using var db = CreateInMemoryDb();
        var cashBox = new CashBox { Name = "Ana Kasa", Active = true };
        var category = new IncomeExpenseCategory { Name = "Onarim", Type = CategoryTypeHelper.Gider, Active = true };
        var duesType = new DuesType { Name = "Standart", Amount = 1000m, Active = true };
        var block = new Block { SiteId = 1, Name = "A" };
        var unit = new Unit { Block = block, UnitNo = "1", Active = true };
        db.AddRange(cashBox, category, duesType, block, unit);
        await db.SaveChangesAsync();

        var group = new BillingGroup { Name = "G1", DuesTypeId = duesType.Id, EffectiveStartPeriod = "2025-2026", Active = true };
        db.BillingGroups.Add(group);
        await db.SaveChangesAsync();

        var collection = new Collection
        {
            BillingGroupId = group.Id,
            UnitId = unit.Id,
            Date = DateTime.UtcNow,
            Amount = 250m,
            PaymentChannel = PaymentChannel.Cash,
            CashBoxId = cashBox.Id
        };
        var ledger = new LedgerTransaction
        {
            Date = DateTime.UtcNow,
            IncomeExpenseCategoryId = category.Id,
            Amount = 250m,
            PaymentChannel = PaymentChannel.Cash,
            CashBoxId = cashBox.Id
        };
        db.AddRange(collection, ledger);
        await db.SaveChangesAsync();

        db.MahsupIslemleri.Add(new MahsupIslem
        {
            CollectionId = collection.Id,
            LedgerTransactionId = ledger.Id,
            UnitId = unit.Id
        });
        await db.SaveChangesAsync();

        var orderService = new TransactionOrderService(db);
        var duesLedger = new DuesLedgerRowService(db);
        var controller = new CashBankController(
            db,
            new CashBankDetailService(db, duesLedger),
            new CollectionService(db),
            new ImportBatchService(db, new HttpContextAccessor()),
            orderService,
            new CashBankTransferService(db, orderService))
        {
            TempData = new TempDataDictionary(new DefaultHttpContext(), new FakeTempDataProvider())
        };

        await controller.DeleteTransaction("cash", cashBox.Id, "ledger", ledger.Id);
        await controller.DeleteTransaction("cash", cashBox.Id, "collection", collection.Id);

        Assert.True(await db.LedgerTransactions.AnyAsync(x => x.Id == ledger.Id));
        Assert.True(await db.Collections.AnyAsync(x => x.Id == collection.Id));
    }

    [Fact]
    public async Task Relational_sqlite_filtered_unique_indexes_allow_recreate_after_soft_delete_and_billing_group_edit()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlite(connection)
            .UseOpenIddict()
            .Options;

        await using var db = new ApplicationDbContext(options);
        await db.Database.EnsureCreatedAsync();

        // 1. Soft-delete edilen Blok ve Aidat Tipi aynı adla yeniden oluşturulabilmeli.
        var block = new Block { SiteId = 1, Name = "Z Blok" };
        var duesType = new DuesType { Name = "Özel Aidat", Amount = 5000m, Active = true };
        db.AddRange(block, duesType);
        await db.SaveChangesAsync();

        db.Blocks.Remove(block);
        db.DuesTypes.Remove(duesType);
        await db.SaveChangesAsync();

        db.Blocks.Add(new Block { SiteId = 1, Name = "Z Blok" });
        db.DuesTypes.Add(new DuesType { Name = "Özel Aidat", Amount = 6000m, Active = true });
        await db.SaveChangesAsync();

        // 2. Mevcut birleşik/normal aidat grubunu düzenlemek unique index hatası vermemeli ve IsMerged korunmalı.
        var billingGroupService = new BillingGroupService(db);
        var seededMerged = await db.BillingGroups.Include(x => x.Units).FirstAsync(x => x.Id == 1);
        Assert.True(seededMerged.IsMerged);

        await billingGroupService.CreateOrUpdateAsync(new BillingGroupFormViewModel
        {
            Id = seededMerged.Id,
            Name = "A1-A2 Güncel",
            DuesTypeId = seededMerged.DuesTypeId,
            EffectiveStartPeriod = seededMerged.EffectiveStartPeriod,
            Active = true,
            SelectedUnitIds = [1, 2]
        });

        var updatedGroup = await db.BillingGroups.AsNoTracking().Include(x => x.Units).FirstAsync(x => x.Id == 1);
        Assert.Equal("A1-A2 Güncel", updatedGroup.Name);
        Assert.True(updatedGroup.IsMerged);
        Assert.Equal(2, updatedGroup.Units.Count);

        // 3. Attachment.Content (byte[]) AuditLogs JSON içine yazılmamalı; Notification/ImportBatchRow denetlenmemeli.
        var auditsBefore = await db.AuditLogs.CountAsync();
        var binary = new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x37 };
        var attachment = new Attachment
        {
            EntityType = nameof(DocumentRecord),
            EntityId = 1,
            FileName = "test.pdf",
            ContentType = "application/pdf",
            ByteSize = binary.Length,
            Content = binary
        };
        db.Attachments.Add(attachment);
        db.Notifications.Add(new Notification { RecipientUserId = "u1", Type = NotificationType.Duyuru, Title = "Test" });
        await db.SaveChangesAsync();

        var attachmentLogs = await db.AuditLogs
            .Where(x => x.EntityName == nameof(Attachment))
            .ToListAsync();
        var createLog = Assert.Single(attachmentLogs);
        Assert.Contains("test.pdf", createLog.NewValuesJson);
        Assert.DoesNotContain(Convert.ToBase64String(binary), createLog.NewValuesJson);
        Assert.Equal(auditsBefore + 1, await db.AuditLogs.CountAsync());
    }

    [Fact]
    public async Task BackupService_builds_injection_safe_arg_list_and_drains_large_process_output()
    {
        var maliciousPath = "/tmp/evil\" --dbname=other \"file.dump";
        var args = BackupService.BuildPgRestoreArgList(
            "Host=db.internal;Port=5432;Database=kumburgazdb;Username=appuser;Password=secret",
            maliciousPath);

        Assert.Equal(maliciousPath, args[^1]);
        Assert.Contains("--no-owner", args);

        // >128 KB stdout üreten alt süreç pipe kilitlenmesine girmeden tamamlanmalı.
        if (OperatingSystem.IsWindows())
        {
            await BackupService.RunProcessAsync(
                "pwsh",
                ["-NoProfile", "-Command", "[Console]::Out.Write(('A' * 150000))"],
                pgPassword: null,
                CancellationToken.None);
        }
        else
        {
            await BackupService.RunProcessAsync(
                "/bin/sh",
                ["-c", "head -c 150000 /dev/zero | tr '\\0' 'A'"],
                pgPassword: null,
                CancellationToken.None);
        }
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("https://evil.example/phish")]
    [InlineData("//evil.example/phish")]
    public async Task Controllers_strip_non_local_returnUrl_values(string unsafeUrl)
    {
        await using var db = CreateInMemoryDb();
        var group = new BillingGroup
        {
            Name = "G1",
            DuesType = new DuesType { Name = "Standart", Amount = 1000m, Active = true },
            EffectiveStartPeriod = "2025-2026",
            Active = true
        };
        var installment = new DuesInstallment
        {
            BillingGroup = group,
            Period = "2025-2026",
            AccrualDate = DateTime.UtcNow,
            DueDate = DateTime.UtcNow,
            Amount = 1000m,
            RemainingAmount = 1000m
        };
        db.DuesInstallments.Add(installment);
        await db.SaveChangesAsync();

        var httpContext = new DefaultHttpContext();
        var actionContext = new ActionContext(
            httpContext,
            new Microsoft.AspNetCore.Routing.RouteData(),
            new Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor());

        var duesLedger = new DuesLedgerRowService(db);
        var collectionsController = new CollectionsController(
            db,
            new CollectionService(db),
            new ImportBatchService(db, new HttpContextAccessor()),
            duesLedger)
        {
            ControllerContext = new ControllerContext(actionContext),
            Url = new UrlHelper(actionContext)
        };

        var createView = Assert.IsType<ViewResult>(await collectionsController.Create(returnUrl: unsafeUrl));
        var createModel = Assert.IsType<CollectionCreateViewModel>(createView.Model);
        Assert.Null(createModel.ReturnUrl);

        var unitLedger = new UnitLedgerService(db, duesLedger);
        var reportsController = new ReportsController(
            db,
            new ReportingService(db, unitLedger, duesLedger),
            new BalanceDetailedReportService(db),
            unitLedger,
            new ResidentAccountService(db, CreateUserManagerWithRoleValidator(db)),
            duesLedger)
        {
            ControllerContext = new ControllerContext(actionContext),
            Url = new UrlHelper(actionContext)
        };

        var editInstView = Assert.IsType<ViewResult>(await reportsController.EditInstallment(installment.Id, unsafeUrl));
        var editInstModel = Assert.IsType<DuesInstallmentEditViewModel>(editInstView.Model);
        Assert.Null(editInstModel.ReturnUrl);
    }

    private static byte[] BuildMinimalOversizedPngHeader(int width, int height)
    {
        using var ms = new MemoryStream();
        // PNG signature
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR chunk (13 bytes)
        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = 8;  // bit depth
        ihdr[9] = 2;  // color type RGB
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        WritePngChunk(ms, "IHDR"u8, ihdr);

        // Minimal compressed IDAT chunk so SKCodec parses header cleanly
        byte[] zlibData;
        using (var zms = new MemoryStream())
        {
            using (var zlib = new ZLibStream(zms, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.WriteByte(0);
            }
            zlibData = zms.ToArray();
        }
        WritePngChunk(ms, "IDAT"u8, zlibData);
        WritePngChunk(ms, "IEND"u8, []);
        return ms.ToArray();
    }

    private static void WritePngChunk(Stream stream, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> lenBytes = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(lenBytes, data.Length);
        stream.Write(lenBytes);
        stream.Write(type);
        stream.Write(data);

        uint crc = 0xFFFF_FFFFu;
        foreach (var b in type) crc = UpdateCrc(crc, b);
        foreach (var b in data) crc = UpdateCrc(crc, b);
        crc ^= 0xFFFF_FFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint UpdateCrc(uint crc, byte b)
    {
        crc ^= b;
        for (var i = 0; i < 8; i++)
        {
            crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return crc;
    }

    private static UserManager<ApplicationUser> CreateUserManagerWithRoleValidator(ApplicationDbContext db)
    {
        var store = new UserStore<ApplicationUser, IdentityRole, ApplicationDbContext>(db);
        var services = new ServiceCollection().BuildServiceProvider();
        var options = new IdentityOptions();
        options.Password.RequireDigit = true;
        options.Password.RequiredLength = 5;
        options.Password.RequireUppercase = false;
        options.Password.RequireLowercase = false;
        options.Password.RequireNonAlphanumeric = false;

        return new UserManager<ApplicationUser>(
            store,
            Options.Create(options),
            new PasswordHasher<ApplicationUser>(),
            [new UserValidator<ApplicationUser>()],
            [new PasswordValidator<ApplicationUser>(), new RoleAwarePasswordValidator()],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services,
            NullLogger<UserManager<ApplicationUser>>.Instance);
    }

    private static ApplicationDbContext CreateInMemoryDb()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        return new ApplicationDbContext(options);
    }

    private sealed class FakeTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}

[Collection(IntegrationCollection.Name)]
public class P0AuthenticationAndPushIntegrationTests(KumburgazAppFactory factory)
{
    private readonly OAuthTestClient _oauth = new(factory);

    [Fact]
    public async Task Login_locks_out_account_after_5_failed_attempts()
    {
        var userName = $"locktest-{Guid.NewGuid():N}";
        await _oauth.CreateUserAsync(userName, "test12345", AppRoles.Personel);

        using var browser = _oauth.CreateBrowser();
        var ip = $"198.51.100.{Random.Shared.Next(1, 250)}";

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var resp = await PostLoginAsync(browser, userName, "yanlisSifre1", ip);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        }

        // 6. denemede doğru şifre girilse bile hesap kilitli olduğu için yönlendirme (giriş) yapılmaz.
        var lockedResponse = await PostLoginAsync(browser, userName, "test12345", ip);
        Assert.Equal(HttpStatusCode.OK, lockedResponse.StatusCode);
        var html = await lockedResponse.Content.ReadAsStringAsync();
        Assert.Contains("kilitlendi", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_rate_limiter_blocks_excessive_post_attempts_per_ip_while_allowing_get()
    {
        using var browser = _oauth.CreateBrowser();
        var ip = $"203.0.113.{Random.Shared.Next(1, 250)}";

        for (var i = 0; i < 15; i++)
        {
            var resp = await PostLoginAsync(browser, $"nonexistent-{i}", "wrong123", ip);
            Assert.NotEqual(HttpStatusCode.TooManyRequests, resp.StatusCode);
        }

        var throttled = await PostLoginAsync(browser, "nonexistent-final", "wrong123", ip);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);

        // GET /Identity/Account/Login hız sınırından etkilenmemeli.
        using var getReq = new HttpRequestMessage(HttpMethod.Get, "/Identity/Account/Login");
        getReq.Headers.Add("CF-Connecting-IP", ip);
        var getResp = await browser.SendAsync(getReq);
        Assert.Equal(HttpStatusCode.OK, getResp.StatusCode);
    }

    [Fact]
    public async Task Push_subscribe_rejects_ssrf_endpoint_and_logout_removes_device_subscription()
    {
        var userName = $"pushtest-{Guid.NewGuid():N}";
        var user = await _oauth.CreateUserAsync(userName, "test12345", AppRoles.SiteYonetici);

        using var browser = _oauth.CreateBrowser();
        await OAuthTestClient.LoginAsync(browser, userName, "test12345");

        var digerPage = await browser.GetAsync("/m/Hesap/Diger");
        Assert.Equal(HttpStatusCode.OK, digerPage.StatusCode);
        var token = ExtractAntiforgeryToken(await digerPage.Content.ReadAsStringAsync());

        // 1. İç ağ SSRF adresi 400 BadRequest ile reddedilmeli.
        var ssrfResp = await browser.PostAsync("/m/Bildirimler/Abone", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["endpoint"] = "http://169.254.169.254/latest/meta-data/",
            ["p256dh"] = "testkey",
            ["auth"] = "testauth"
        }));
        Assert.Equal(HttpStatusCode.BadRequest, ssrfResp.StatusCode);

        // 2. Geçerli FCM HTTPS adresi kabul edilmeli ve çıkışta (Logout) silinmeli.
        var validEndpoint = $"https://fcm.googleapis.com/fcm/send/{Guid.NewGuid():N}";
        var okResp = await browser.PostAsync("/m/Bildirimler/Abone", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["endpoint"] = validEndpoint,
            ["p256dh"] = "testkey",
            ["auth"] = "testauth"
        }));
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);

        var logoutResp = await browser.PostAsync("/Identity/Account/Logout", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token,
            ["pushEndpoint"] = validEndpoint
        }));
        Assert.Equal(HttpStatusCode.Redirect, logoutResp.StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Assert.False(await db.PushSubscriptions.AnyAsync(x => x.UserId == user.Id && x.Endpoint == validEndpoint));
    }

    private static async Task<HttpResponseMessage> PostLoginAsync(HttpClient browser, string userName, string password, string ip)
    {
        using var getReq = new HttpRequestMessage(HttpMethod.Get, "/Identity/Account/Login");
        getReq.Headers.Add("CF-Connecting-IP", ip);
        var getResp = await browser.SendAsync(getReq);
        var token = ExtractAntiforgeryToken(await getResp.Content.ReadAsStringAsync());

        using var postReq = new HttpRequestMessage(HttpMethod.Post, "/Identity/Account/Login")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Input.UserNameOrEmail"] = userName,
                ["Input.Password"] = password
            })
        };
        postReq.Headers.Add("CF-Connecting-IP", ip);
        return await browser.SendAsync(postReq);
    }

    private static string ExtractAntiforgeryToken(string html)
    {
        var match = Regex.Match(html, """name="__RequestVerificationToken"[^>]*value="([^"]+)""", RegexOptions.IgnoreCase);
        Assert.True(match.Success, "Antiforgery token bulunamadı.");
        return WebUtility.HtmlDecode(match.Groups[1].Value);
    }
}
