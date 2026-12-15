using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Kumburgaz.Web.Data.Migrations
{
    /// <inheritdoc />
    public partial class HardenSoftDeleteIndexesAndMobilePin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Units_BlockId_UnitNo",
                table: "Units");

            migrationBuilder.DropIndex(
                name: "IX_MahsupIslemleri_CollectionId",
                table: "MahsupIslemleri");

            migrationBuilder.DropIndex(
                name: "IX_MahsupIslemleri_LedgerTransactionId",
                table: "MahsupIslemleri");

            migrationBuilder.DropIndex(
                name: "IX_DuesTypes_Name",
                table: "DuesTypes");

            migrationBuilder.DropIndex(
                name: "IX_DuesInstallments_BillingGroupId_Period_UnitId",
                table: "DuesInstallments");

            migrationBuilder.DropIndex(
                name: "IX_CombinedUnitMembers_CombinedUnitId_ComponentUnitId",
                table: "CombinedUnitMembers");

            migrationBuilder.DropIndex(
                name: "IX_Blocks_SiteId_Name",
                table: "Blocks");

            migrationBuilder.DropIndex(
                name: "IX_BillingGroupUnits_BillingGroupId_UnitId_StartPeriod",
                table: "BillingGroupUnits");

            migrationBuilder.AlterColumn<string>(
                name: "MobilePassword",
                table: "Accounts",
                type: "character varying(512)",
                maxLength: 512,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(12)",
                oldMaxLength: 12,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Units_BlockId_UnitNo",
                table: "Units",
                columns: new[] { "BlockId", "UnitNo" },
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_MahsupIslemleri_CollectionId",
                table: "MahsupIslemleri",
                column: "CollectionId",
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_MahsupIslemleri_LedgerTransactionId",
                table: "MahsupIslemleri",
                column: "LedgerTransactionId",
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_DuesTypes_Name",
                table: "DuesTypes",
                column: "Name",
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_DuesInstallments_BillingGroupId_Period_UnitId",
                table: "DuesInstallments",
                columns: new[] { "BillingGroupId", "Period", "UnitId" },
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_CombinedUnitMembers_CombinedUnitId_ComponentUnitId",
                table: "CombinedUnitMembers",
                columns: new[] { "CombinedUnitId", "ComponentUnitId" },
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_SiteId_Name",
                table: "Blocks",
                columns: new[] { "SiteId", "Name" },
                unique: true,
                filter: "NOT \"IsDeleted\"");

            migrationBuilder.CreateIndex(
                name: "IX_BillingGroupUnits_BillingGroupId_UnitId_StartPeriod",
                table: "BillingGroupUnits",
                columns: new[] { "BillingGroupId", "UnitId", "StartPeriod" },
                unique: true,
                filter: "NOT \"IsDeleted\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Units_BlockId_UnitNo",
                table: "Units");

            migrationBuilder.DropIndex(
                name: "IX_MahsupIslemleri_CollectionId",
                table: "MahsupIslemleri");

            migrationBuilder.DropIndex(
                name: "IX_MahsupIslemleri_LedgerTransactionId",
                table: "MahsupIslemleri");

            migrationBuilder.DropIndex(
                name: "IX_DuesTypes_Name",
                table: "DuesTypes");

            migrationBuilder.DropIndex(
                name: "IX_DuesInstallments_BillingGroupId_Period_UnitId",
                table: "DuesInstallments");

            migrationBuilder.DropIndex(
                name: "IX_CombinedUnitMembers_CombinedUnitId_ComponentUnitId",
                table: "CombinedUnitMembers");

            migrationBuilder.DropIndex(
                name: "IX_Blocks_SiteId_Name",
                table: "Blocks");

            migrationBuilder.DropIndex(
                name: "IX_BillingGroupUnits_BillingGroupId_UnitId_StartPeriod",
                table: "BillingGroupUnits");

            migrationBuilder.AlterColumn<string>(
                name: "MobilePassword",
                table: "Accounts",
                type: "character varying(12)",
                maxLength: 12,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(512)",
                oldMaxLength: 512,
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Units_BlockId_UnitNo",
                table: "Units",
                columns: new[] { "BlockId", "UnitNo" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MahsupIslemleri_CollectionId",
                table: "MahsupIslemleri",
                column: "CollectionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MahsupIslemleri_LedgerTransactionId",
                table: "MahsupIslemleri",
                column: "LedgerTransactionId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DuesTypes_Name",
                table: "DuesTypes",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_DuesInstallments_BillingGroupId_Period_UnitId",
                table: "DuesInstallments",
                columns: new[] { "BillingGroupId", "Period", "UnitId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CombinedUnitMembers_CombinedUnitId_ComponentUnitId",
                table: "CombinedUnitMembers",
                columns: new[] { "CombinedUnitId", "ComponentUnitId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Blocks_SiteId_Name",
                table: "Blocks",
                columns: new[] { "SiteId", "Name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillingGroupUnits_BillingGroupId_UnitId_StartPeriod",
                table: "BillingGroupUnits",
                columns: new[] { "BillingGroupId", "UnitId", "StartPeriod" },
                unique: true);
        }
    }
}
