using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class HardenFinancialSchemaAndSyncTrigger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TopUpRequests_Wallets_WalletId",
                table: "TopUpRequests");

            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_Bookings_BookingId",
                table: "Transactions");

            migrationBuilder.DropForeignKey(
                name: "FK_Wallets_Users_UserId",
                table: "Wallets");

            migrationBuilder.DropForeignKey(
                name: "FK_WalletTransactions_Wallets_WalletId",
                table: "WalletTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_Withdrawals_Wallets_WalletId",
                table: "Withdrawals");

            migrationBuilder.AddCheckConstraint(
                name: "CK_WalletTransaction_PositiveAmount",
                table: "WalletTransactions",
                sql: "\"Amount\" > 0");

            migrationBuilder.AddForeignKey(
                name: "FK_TopUpRequests_Wallets_WalletId",
                table: "TopUpRequests",
                column: "WalletId",
                principalTable: "Wallets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_Bookings_BookingId",
                table: "Transactions",
                column: "BookingId",
                principalTable: "Bookings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Wallets_Users_UserId",
                table: "Wallets",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_WalletTransactions_Wallets_WalletId",
                table: "WalletTransactions",
                column: "WalletId",
                principalTable: "Wallets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Withdrawals_Wallets_WalletId",
                table: "Withdrawals",
                column: "WalletId",
                principalTable: "Wallets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Synchronize PostgreSQL trigger with AppDbContext terminal immutability rules:
            // - Block DELETE on all Transaction rows
            // - Block UPDATE on SessionPayoutCredit, PlatformFeeReversal, and terminal statuses (Released, Succeeded, Refunded)
            // - Block UPDATE on Failed except valid external refund settlement retry (Failed + SettlementRequired=true -> Succeeded + SettlementRequired=false)
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION tutorhub_guard_settled_transaction()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Transaction records cannot be deleted (INV-LEDGER-007). Id=%', OLD."Id";
                    END IF;
                    IF OLD."Type" IN ('SessionPayoutCredit', 'PlatformFeeReversal')
                       OR OLD."Status" IN ('Released', 'Succeeded', 'Refunded') THEN
                        RAISE EXCEPTION 'Settled historical financial records are immutable (INV-LEDGER-007). Id=%', OLD."Id";
                    END IF;
                    IF OLD."Status" = 'Failed' THEN
                        IF OLD."Type" = 'StudentRefund'
                           AND OLD."SettlementRequired" = TRUE
                           AND NEW."Status" = 'Succeeded'
                           AND NEW."SettlementRequired" = FALSE
                           AND (to_jsonb(OLD) - 'Status' - 'SettlementRequired' - 'RefundedAt' - 'PaymentGatewayRef')
                             = (to_jsonb(NEW) - 'Status' - 'SettlementRequired' - 'RefundedAt' - 'PaymentGatewayRef') THEN
                            RETURN NEW;
                        END IF;
                        RAISE EXCEPTION 'Settled historical financial records are immutable (INV-LEDGER-007). Id=%', OLD."Id";
                    END IF;
                    RETURN NEW;
                END; $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_TopUpRequests_Wallets_WalletId",
                table: "TopUpRequests");

            migrationBuilder.DropForeignKey(
                name: "FK_Transactions_Bookings_BookingId",
                table: "Transactions");

            migrationBuilder.DropForeignKey(
                name: "FK_Wallets_Users_UserId",
                table: "Wallets");

            migrationBuilder.DropForeignKey(
                name: "FK_WalletTransactions_Wallets_WalletId",
                table: "WalletTransactions");

            migrationBuilder.DropForeignKey(
                name: "FK_Withdrawals_Wallets_WalletId",
                table: "Withdrawals");

            migrationBuilder.DropCheckConstraint(
                name: "CK_WalletTransaction_PositiveAmount",
                table: "WalletTransactions");

            migrationBuilder.AddForeignKey(
                name: "FK_TopUpRequests_Wallets_WalletId",
                table: "TopUpRequests",
                column: "WalletId",
                principalTable: "Wallets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Transactions_Bookings_BookingId",
                table: "Transactions",
                column: "BookingId",
                principalTable: "Bookings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Wallets_Users_UserId",
                table: "Wallets",
                column: "UserId",
                principalTable: "Users",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_WalletTransactions_Wallets_WalletId",
                table: "WalletTransactions",
                column: "WalletId",
                principalTable: "Wallets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Withdrawals_Wallets_WalletId",
                table: "Withdrawals",
                column: "WalletId",
                principalTable: "Wallets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION tutorhub_guard_settled_transaction()
                RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'Transaction records cannot be deleted (INV-LEDGER-007). Id=%', OLD."Id";
                    END IF;
                    IF OLD."Type" IN ('SessionPayoutCredit', 'PlatformFeeReversal')
                       OR OLD."Status" IN ('Released', 'Succeeded') THEN
                        RAISE EXCEPTION 'Settled historical financial records are immutable (INV-LEDGER-007). Id=%', OLD."Id";
                    END IF;
                    RETURN NEW;
                END; $$;
                """);
        }
    }
}
