using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TutorHub.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTransactionExternalSettlementRef : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ExternalSettlementRef",
                table: "Transactions",
                type: "character varying(256)",
                maxLength: 256,
                nullable: true);

            // Keep PostgreSQL immutability trigger in sync with AppDbContext.IsInvalidSettledTransactionModification:
            // permit setting ExternalSettlementRef when retrying a Failed external refund settlement.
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
                           AND (to_jsonb(OLD) - 'Status' - 'SettlementRequired' - 'RefundedAt' - 'PaymentGatewayRef' - 'ExternalSettlementRef')
                             = (to_jsonb(NEW) - 'Status' - 'SettlementRequired' - 'RefundedAt' - 'PaymentGatewayRef' - 'ExternalSettlementRef') THEN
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

            migrationBuilder.DropColumn(
                name: "ExternalSettlementRef",
                table: "Transactions");
        }
    }
}
