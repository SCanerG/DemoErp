using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Demo.Api.Data.Migrations;

// Shared AI queue and node registry for running the application on several computers.
// Plain SQL tables: they are used only through AiJobQueue and are not part of the EF model.
[DbContext(typeof(AppDbContext))]
[Migration("20261208000000_AiClusterQueue")]
public sealed class AiClusterQueue : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE "AiClusterNodes" (
            "Name" character varying(40) PRIMARY KEY,
            "Priority" integer NOT NULL,
            "Capacity" integer NOT NULL,
            "AcceptFast" boolean NOT NULL,
            "AcceptThink" boolean NOT NULL,
            "Gpu" boolean NOT NULL,
            "LastSeen" timestamp with time zone NOT NULL);
        CREATE TABLE "AiClusterJobs" (
            "Id" uuid PRIMARY KEY,
            "UserId" uuid NOT NULL REFERENCES "Users" ("Id") ON DELETE CASCADE,
            "ClientRequestId" uuid NOT NULL,
            "Kind" character varying(8) NOT NULL CHECK ("Kind" IN ('fast','think')),
            "State" character varying(16) NOT NULL CHECK ("State" IN ('queued','running','done','failed','cancelled')),
            "Request" text NOT NULL,
            "Role" character varying(32) NOT NULL,
            "SecurityVersion" integer NOT NULL,
            "Response" text,
            "Error" character varying(64),
            "Node" character varying(40),
            "AvoidNode" character varying(40),
            "Lease" character varying(40),
            "LeaseUntil" timestamp with time zone,
            "Attempts" integer NOT NULL DEFAULT 0,
            "CreatedAt" timestamp with time zone NOT NULL DEFAULT clock_timestamp(),
            "StartedAt" timestamp with time zone,
            "UpdatedAt" timestamp with time zone NOT NULL DEFAULT clock_timestamp(),
            "EndedAt" timestamp with time zone,
            UNIQUE ("UserId", "ClientRequestId"));
        CREATE INDEX "IX_AiClusterJobs_State_CreatedAt" ON "AiClusterJobs" ("State", "CreatedAt");
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DROP TABLE "AiClusterJobs";
        DROP TABLE "AiClusterNodes";
        """);
}
