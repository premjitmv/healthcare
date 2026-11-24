using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Healthcare.Workflow.Infrastructure;

public sealed class Snapshot
{
    public Guid Id { get; set; }
    public long Revision { get; set; }
    public required string Data { get; set; }
}

public sealed class Outbox
{
    public Guid Id { get; set; }
    public long Sequence { get; set; }
    public Guid AggregateId { get; set; }
    public required string Payload { get; set; }
    public DateTimeOffset? PublishedAt { get; set; }
}

public sealed class Inbox
{
    public Guid Id { get; set; }
}

public sealed class CommandLog
{
    public Guid Id { get; set; }
    public required string Fingerprint { get; set; }
    public required string Result { get; set; }
}

public sealed class Audit
{
    public Guid Id { get; set; }
    public Guid AggregateId { get; set; }
    public Guid CorrelationId { get; set; }
    public required string Actor { get; set; }
    public required string Action { get; set; }
    public DateTimeOffset At { get; set; }
}

public sealed class Store(DbContextOptions<Store> options) : DbContext(options)
{
    public DbSet<Snapshot> Snapshots => Set<Snapshot>();
    public DbSet<Outbox> Outbox => Set<Outbox>();
    public DbSet<Inbox> Inbox => Set<Inbox>();
    public DbSet<CommandLog> Commands => Set<CommandLog>();
    public DbSet<Audit> Audit => Set<Audit>();

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<Snapshot>().Property(row => row.Revision).IsConcurrencyToken();
        model.Entity<Outbox>().Property(row => row.Sequence).ValueGeneratedOnAdd();
        model.Entity<Outbox>().HasIndex(row => row.Sequence);
    }
}

[DbContext(typeof(Store))]
[Migration("202611240001_Workflow")]
public sealed class InitialWorkflow : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE TABLE "Snapshots" ("Id" uuid PRIMARY KEY, "Revision" bigint NOT NULL, "Data" text NOT NULL);
        CREATE TABLE "Outbox" ("Id" uuid PRIMARY KEY, "Sequence" bigint GENERATED ALWAYS AS IDENTITY, "AggregateId" uuid NOT NULL, "Payload" text NOT NULL, "PublishedAt" timestamptz);
        CREATE INDEX "IX_Outbox_Sequence" ON "Outbox" ("Sequence");
        CREATE TABLE "Inbox" ("Id" uuid PRIMARY KEY);
        CREATE TABLE "Commands" ("Id" uuid PRIMARY KEY, "Fingerprint" text NOT NULL, "Result" text NOT NULL);
        CREATE TABLE "Audit" ("Id" uuid PRIMARY KEY, "AggregateId" uuid NOT NULL, "CorrelationId" uuid NOT NULL, "Actor" text NOT NULL, "Action" text NOT NULL, "At" timestamptz NOT NULL);
        """);

    protected override void Down(MigrationBuilder migration) =>
        migration.Sql("""DROP TABLE "Audit", "Commands", "Inbox", "Outbox", "Snapshots";""");
}
