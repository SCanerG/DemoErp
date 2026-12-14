// Bilgisayarların ortak yapay zekâ sırası. Sıra paylaşılan PostgreSQL veritabanında durur; bilgisayarlar
// birbirine bağlanmaz, her biri boşaldıkça sıradaki işi kendisi alır. Bütün saatler veritabanı saatidir,
// böylece bilgisayarların saat farkı sonucu etkilemez.
using System.Security.Claims;
using System.Text.Json;
using Demo.Api.Data;
using Demo.Api.Errors;
using Microsoft.EntityFrameworkCore;

namespace Demo.Api.AI.Cluster;

public sealed record AiJobSubmit(Guid ClientRequestId, AiChatRequest Request);
public sealed record AiJobView(Guid Id, string State, string Kind, string? Node, int Ahead, int EstimatedSeconds, JsonElement? Response, string? Error);
public sealed record AiNodeView(string Name, int Priority, bool Fast, bool Think, bool Online, int Running);

// Veritabanı satırları (Entity Framework modeline dahil değildir).
public sealed class ClaimedJob
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public string Role { get; set; } = "";
    public int SecurityVersion { get; set; }
    public string Request { get; set; } = "";
    public string Lease { get; set; } = "";
}
public sealed class JobRow
{
    public Guid Id { get; set; }
    public string State { get; set; } = "";
    public string Kind { get; set; } = "";
    public string? Node { get; set; }
    public string? Response { get; set; }
    public string? Error { get; set; }
}
public sealed class NodeRow
{
    public string Name { get; set; } = "";
    public int Priority { get; set; }
    public int Capacity { get; set; }
    public bool AcceptFast { get; set; }
    public bool AcceptThink { get; set; }
    public bool Gpu { get; set; }
    public bool Online { get; set; }
    public int Running { get; set; }
    // Veri cevabı verilmiş, yorumu hâlâ yazılan sorular (yorum, işi alan bilgisayarda yazılır).
    public int Commenting { get; set; }
    // Bunların ekran kartında çalışanları; kalanı işlemcidedir (kartsız bilgisayarda hepsi).
    public int RunningGpu { get; set; }
    public int CommentingGpu { get; set; }
    public int Load => Running + Commenting;
    public int CpuLoad => Gpu ? Load - RunningGpu - CommentingGpu : Load;
    public int Free => Math.Max(0, Capacity - Load);
}

public sealed class AiJobQueue(AppDbContext db)
{
    public const int MaxAttempts = 3;
    private const int UserLimit = 3, QueueLimit = 50;

    private Task<int> Execute(string sql, CancellationToken ct, params object[] values) => db.Database.ExecuteSqlRawAsync(sql, values, ct);
    private Task<List<T>> Query<T>(string sql, CancellationToken ct, params object[] values) => db.Database.SqlQueryRaw<T>(sql, values).ToListAsync(ct);

    // ---- Bilgisayar kaydı ----

    // "Ben buradayım" sinyali. İlk çağrıda bilgisayarı kaydeder.
    public Task Heartbeat(ClusterOptions node, CancellationToken ct) => Execute("""
        INSERT INTO "AiClusterNodes" ("Name","Priority","Capacity","AcceptFast","AcceptThink","Gpu","LastSeen")
        VALUES ({0},{1},{2},{3},{4},{5},now())
        ON CONFLICT ("Name") DO UPDATE SET "Priority"={1},"Capacity"={2},"AcceptFast"={3},"AcceptThink"={4},"Gpu"={5},"LastSeen"=now()
        """, ct, node.Node, node.Priority, node.Capacity, node.Fast, node.Think, node.Gpu);

    // Bilgisayar düzgün kapatılırken: kayıt silinir ve yarım kalan işler deneme hakkı harcamadan sıraya döner.
    public async Task Leave(string node, CancellationToken ct)
    {
        await Execute("""
            UPDATE "AiClusterJobs" SET "State"='queued',"Node"=NULL,"Lease"=NULL,"Attempts"=GREATEST("Attempts"-1,0),"UpdatedAt"=now()
            WHERE "Node"={0} AND "State"='running'
            """, ct, node);
        await Execute("""DELETE FROM "AiClusterNodes" WHERE "Name"={0}""", ct, node);
    }

    // 20 saniyedir sinyal vermeyen bilgisayar çevrimdışı sayılır.
    public Task<List<NodeRow>> Nodes(CancellationToken ct) => Query<NodeRow>("""
        SELECT n."Name", n."Priority", n."Capacity", n."AcceptFast", n."AcceptThink", n."Gpu",
               n."LastSeen" > now() - interval '20 seconds' AS "Online",
               (SELECT count(*)::int FROM "AiClusterJobs" j WHERE j."Node"=n."Name" AND j."State"='running' AND j."LeaseUntil">now()) AS "Running",
               -- 2 dakikadır hiç ilerlemeyen yorum (ör. bilgisayar kapandı) sayılmaz.
               (SELECT count(*)::int FROM "AiClusterJobs" j WHERE j."Node"=n."Name" AND j."State"='done' AND j."UpdatedAt">now()-interval '2 minutes'
                    AND j."Response" IS NOT NULL AND (j."Response"::jsonb->>'commentaryPending')='true') AS "Commenting",
               (SELECT count(*)::int FROM "AiClusterJobs" j WHERE j."Node"=n."Name" AND j."State"='running' AND j."LeaseUntil">now()
                    AND (j."Request"::jsonb->>'compute')='gpu') AS "RunningGpu",
               (SELECT count(*)::int FROM "AiClusterJobs" j WHERE j."Node"=n."Name" AND j."State"='done' AND j."UpdatedAt">now()-interval '2 minutes'
                    AND j."Response" IS NOT NULL AND (j."Response"::jsonb->>'commentaryPending')='true'
                    AND (j."Response"::jsonb->>'compute')='gpu') AS "CommentingGpu"
        FROM "AiClusterNodes" n ORDER BY n."Priority", n."Name"
        """, ct);

    // ---- Kullanıcı tarafı ----

    public async Task<Guid> Submit(AiJobSubmit input, Guid user, string role, int securityVersion, CancellationToken ct)
    {
        // Aynı istek ikinci kez gelirse (çift tıklama, bağlantı kopması) yeni iş açılmaz.
        var existing = await Find(user, input.ClientRequestId, ct);
        if (existing is Guid found) return found;
        var kind = input.Request.Think ? "think" : "fast";
        if (!(await Nodes(ct)).Any(n => n.Online && (kind == "think" ? n.AcceptThink : n.AcceptFast)))
            throw new BusinessException(kind == "think" ? "clusterNoThinkServer" : "clusterNoServer", 503);
        var counts = await Query<int>("""
            SELECT count(*)::int AS "Value" FROM "AiClusterJobs" WHERE "State" IN ('queued','running') AND "UserId"={0}
            """, ct, user);
        if (counts[0] >= UserLimit) throw new BusinessException("clusterUserLimit", 429);
        var total = await Query<int>("""SELECT count(*)::int AS "Value" FROM "AiClusterJobs" WHERE "State"='queued'""", ct);
        if (total[0] >= QueueLimit) throw new BusinessException("clusterQueueFull", 503);
        await Execute("""
            INSERT INTO "AiClusterJobs" ("Id","UserId","ClientRequestId","Kind","State","Request","Role","SecurityVersion")
            VALUES ({0},{1},{2},{3},'queued',{4},{5},{6}) ON CONFLICT ("UserId","ClientRequestId") DO NOTHING
            """, ct, Guid.NewGuid(), user, input.ClientRequestId, kind, JsonSerializer.Serialize(input.Request, AiAssistantService.Json), role, securityVersion);
        return (await Find(user, input.ClientRequestId, ct))!.Value;
    }

    private async Task<Guid?> Find(Guid user, Guid clientRequestId, CancellationToken ct)
    {
        var rows = await Query<Guid>("""
            SELECT "Id" AS "Value" FROM "AiClusterJobs" WHERE "UserId"={0} AND "ClientRequestId"={1}
            """, ct, user, clientRequestId);
        return rows.Count == 0 ? null : rows[0];
    }

    // İşin durumu, önünde kaç soru olduğu ve tahmini bekleme. Yalnızca işin sahibi görebilir.
    public async Task<AiJobView> Read(Guid id, Guid user, CancellationToken ct)
    {
        var row = (await Query<JobRow>("""
            SELECT "Id","State","Kind","Node","Response","Error" FROM "AiClusterJobs" WHERE "Id"={0} AND "UserId"={1}
            """, ct, id, user)).FirstOrDefault() ?? throw new BusinessException("clusterJobNotFound", 404);
        var ahead = 0;
        var wait = 0;
        if (row.State == "queued")
        {
            var eligible = (await Nodes(ct)).Where(n => n.Online && (row.Kind == "think" ? n.AcceptThink : n.AcceptFast)).ToList();
            // Önündekiler: aynı türden daha eski bekleyenler ve uygun bilgisayarlarda şu an çalışan işler.
            var waiting = await Query<int>("""
                SELECT count(*)::int AS "Value" FROM "AiClusterJobs" o, "AiClusterJobs" j
                WHERE j."Id"={0} AND o."State"='queued' AND o."Kind"=j."Kind" AND (o."CreatedAt",o."Id") < (j."CreatedAt",j."Id")
                """, ct, id);
            ahead = waiting[0] + eligible.Sum(n => n.Running);
            var average = await Query<int>("""
                SELECT COALESCE(avg(extract(epoch FROM "EndedAt"-"StartedAt")),{1})::int AS "Value" FROM
                (SELECT "StartedAt","EndedAt" FROM "AiClusterJobs" WHERE "State"='done' AND "Kind"={0} ORDER BY "EndedAt" DESC LIMIT 10) recent
                """, ct, row.Kind, row.Kind == "think" ? 60 : 15);
            var capacity = Math.Max(1, eligible.Sum(n => n.Capacity));
            wait = Math.Max(1, average[0]) * ((ahead + capacity - 1) / capacity);
        }
        JsonElement? response = row.State == "done" && row.Response is not null ? JsonSerializer.Deserialize<JsonElement>(row.Response) : null;
        return new(row.Id, row.State, row.Kind, row.Node, ahead, wait, response, row.Error);
    }

    public Task Cancel(Guid id, Guid user, CancellationToken ct) => Execute("""
        UPDATE "AiClusterJobs" SET "State"='cancelled',"Lease"=NULL,"EndedAt"=now(),"UpdatedAt"=now()
        WHERE "Id"={0} AND "UserId"={1} AND "State" IN ('queued','running')
        """, ct, id, user);

    // ---- Bilgisayar tarafı ----

    // Bu bilgisayarın alacağı sıradaki işi seçip kilitler. Tek SQL komutudur; iki bilgisayar aynı işi alamaz.
    public async Task<ClaimedJob?> Claim(ClusterOptions node, CancellationToken ct)
    {
        var nodes = await Nodes(ct);
        if (nodes.Where(n => n.Name == node.Node).Sum(n => n.Running) >= node.Capacity) return null;
        // Daha öncelikli bilgisayarlardaki boş yer kadar hızlı soru onlara bırakılır. 6 saniyeyi geçen
        // soru ise bekletilmez (öncelikli bilgisayar aniden kapanmış olabilir).
        // Boş yer hesabında yazılmakta olan yorumlar da sayılır: veri cevabı çabuk biter ama yorum kartı meşgul eder.
        var others = nodes.Where(n => n.Online && n.AcceptFast && n.Name != node.Node).ToList();
        // İşlemci sorusu: işlemcisinde daha az iş olan (eşitse daha öncelikli) ve yeni soru alabilecek her bilgisayara
        // sıradaki bir soru bırakılır. İşlemci yorumları tek tek yazdığı için yığılma burada en çok süreyi uzatır.
        var myCpuLoad = nodes.Where(n => n.Name == node.Node).Sum(n => n.CpuLoad);
        var betterFree = others.Count(n => n.Running < n.Capacity && (n.CpuLoad < myCpuLoad || n.CpuLoad == myCpuLoad && n.Priority < node.Priority));
        // Ekran kartı istenen soru, o an daha az işi olan ekran kartlı bilgisayara bırakılır; eşitlikte öncelik karar verir.
        var myLoad = nodes.Where(n => n.Name == node.Node).Sum(n => n.Load);
        var betterGpuFree = node.Gpu
            ? others.Where(n => n.Gpu && (n.Load < myLoad || n.Load == myLoad && n.Priority < node.Priority)).Sum(n => n.Free)
            : others.Where(n => n.Priority < node.Priority).Sum(n => n.Free);
        // Ekran kartı istenen soru (yorumu da aynı bilgisayarda yazılır) ekran kartlı bilgisayara bırakılır.
        // Açık ekran kartlı bilgisayar yoksa veya soru 15 saniyedir bekliyorsa kartsız bilgisayar da alır.
        var takeGpu = node.Gpu || !nodes.Any(n => n.Online && n.AcceptFast && n.Gpu && n.Name != node.Node);
        var lease = Guid.NewGuid().ToString("N");
        var rows = await Query<ClaimedJob>("""
            UPDATE "AiClusterJobs" SET "State"='running',"Node"={0},"Lease"={1},"LeaseUntil"=now()+interval '30 seconds',
                   "Attempts"="Attempts"+1,"StartedAt"=now(),"UpdatedAt"=now(),"Response"=NULL
            WHERE "Id" = (
                SELECT j."Id" FROM "AiClusterJobs" j
                WHERE (j."State"='queued' OR (j."State"='running' AND j."LeaseUntil"<now()))
                  AND j."Attempts"<{5}
                  AND (j."AvoidNode" IS DISTINCT FROM {0} OR j."UpdatedAt"<now()-interval '10 seconds')
                  AND ({6} OR COALESCE(j."Request"::jsonb->>'compute','') <> 'gpu' OR j."CreatedAt"<now()-interval '15 seconds')
                  AND ((j."Kind"='think' AND {3}) OR (j."Kind"='fast' AND {2} AND (
                        j."CreatedAt"<now()-interval '6 seconds'
                        OR (SELECT count(*) FROM "AiClusterJobs" o WHERE o."State"='queued' AND o."Kind"='fast'
                            AND (o."CreatedAt",o."Id")<(j."CreatedAt",j."Id"))
                            >= CASE WHEN COALESCE(j."Request"::jsonb->>'compute','')='gpu' THEN {7} ELSE {4} END)))
                ORDER BY j."CreatedAt", j."Id"
                FOR UPDATE SKIP LOCKED LIMIT 1)
            RETURNING "Id","UserId","Role","SecurityVersion","Request","Lease"
            """, ct, node.Node, lease, node.Fast, node.Think, betterFree, MaxAttempts, takeGpu, betterGpuFree);
        return rows.FirstOrDefault();
    }

    // Çalışan iş için süre uzatır. false dönerse iş iptal edilmiş veya başka bilgisayara geçmiştir.
    public async Task<bool> Renew(ClaimedJob job, CancellationToken ct) => await Execute("""
        UPDATE "AiClusterJobs" SET "LeaseUntil"=now()+interval '30 seconds' WHERE "Id"={0} AND "Lease"={1} AND "State"='running'
        """, ct, job.Id, job.Lease) == 1;

    // Bitmiş işin cevabına yorum eklenir (ara metin veya son hâl). Yalnızca işi bitiren bilgisayar yazabilir.
    public Task Commentary(Guid id, string node, string response, CancellationToken ct) => Execute("""
        UPDATE "AiClusterJobs" SET "Response"={2},"UpdatedAt"=now() WHERE "Id"={0} AND "Node"={1} AND "State"='done'
        """, ct, id, node, response);

    // Sonuç yalnızca işi hâlâ elinde tutan bilgisayardan kabul edilir.
    public Task Complete(ClaimedJob job, string response, CancellationToken ct) => Execute("""
        UPDATE "AiClusterJobs" SET "State"='done',"Response"={2},"Lease"=NULL,"EndedAt"=now(),"UpdatedAt"=now()
        WHERE "Id"={0} AND "Lease"={1} AND "State"='running'
        """, ct, job.Id, job.Lease, response);

    // retry: sorun bu bilgisayara özgüyse (model kapalı gibi) iş başka bilgisayarın alması için sıraya döner.
    public Task Fail(ClaimedJob job, string node, string error, bool retry, CancellationToken ct) => Execute("""
        UPDATE "AiClusterJobs" SET
               "State"=CASE WHEN {3} AND "Attempts"<{4} THEN 'queued' ELSE 'failed' END,
               "Error"={2},"AvoidNode"={5},"Lease"=NULL,"UpdatedAt"=now(),
               "EndedAt"=CASE WHEN {3} AND "Attempts"<{4} THEN NULL ELSE now() END
        WHERE "Id"={0} AND "Lease"={1} AND "State"='running'
        """, ct, job.Id, job.Lease, error, retry, MaxAttempts, node);

    // Temizlik: sahipsiz kalan işler kapatılır, bir saatten eski kayıtlar (soru metinleriyle) silinir.
    public async Task Clean(CancellationToken ct)
    {
        await Execute("""
            UPDATE "AiClusterJobs" SET "State"='failed',"Error"='clusterJobFailed',"Lease"=NULL,"EndedAt"=now(),"UpdatedAt"=now()
            WHERE ("State"='running' AND "LeaseUntil"<now() AND "Attempts">={0})
               OR ("State"='queued' AND "UpdatedAt"<now()-interval '10 minutes')
            """, ct, MaxAttempts);
        await Execute("""DELETE FROM "AiClusterJobs" WHERE "EndedAt"<now()-interval '1 hour'""", ct);
    }
}
