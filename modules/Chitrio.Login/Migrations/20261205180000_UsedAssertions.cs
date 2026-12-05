using FluentMigrator;
using Smartstore.Core.Data.Migrations;

namespace Chitrio.Login.Migrations;

/// <summary>Used assertion ids (single use across restarts). Rows expire a few minutes after the assertion and are swept.</summary>
[MigrationVersion("2026-12-05 18:00:00", "Chitrio.Login: used assertion ids")]
internal class UsedAssertions : Migration
{
    public const string Table = "ChitrioLoginJti";

    public override void Up()
    {
        if (!Schema.Table(Table).Exists())
        {
            Create.Table(Table)
                .WithIdColumn()
                .WithColumn("Jti").AsString(100).NotNullable().Unique("IX_ChitrioLoginJti_Jti")
                .WithColumn("ExpiresUnix").AsInt64().NotNullable().Indexed("IX_ChitrioLoginJti_Expires");
        }
    }

    public override void Down()
    {
        if (Schema.Table(Table).Exists()) Delete.Table(Table);
    }
}
