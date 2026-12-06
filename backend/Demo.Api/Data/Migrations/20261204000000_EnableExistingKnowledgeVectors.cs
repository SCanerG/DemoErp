using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Demo.Api.Data.Migrations;

// Older databases could run the knowledge migration before pgvector was available.
[DbContext(typeof(AppDbContext))]
[Migration("20261204000000_EnableExistingKnowledgeVectors")]
public sealed class EnableExistingKnowledgeVectors : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        DO $block$
        BEGIN
            IF EXISTS (SELECT 1 FROM pg_available_extensions WHERE name = 'vector') THEN
                CREATE EXTENSION IF NOT EXISTS vector;
                ALTER TABLE "KnowledgeChunks" ADD COLUMN IF NOT EXISTS "Embedding" vector;
            END IF;
        EXCEPTION WHEN insufficient_privilege THEN
            RAISE NOTICE 'Knowledge vector storage requires operator installation.';
        END $block$;
        """);

    // The column belongs to EnterpriseKnowledge and may already contain embeddings.
    protected override void Down(MigrationBuilder migrationBuilder) { }
}
