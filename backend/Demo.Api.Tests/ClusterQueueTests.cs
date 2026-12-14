// Çoklu bilgisayar sırasının testleri: öncelik, düşünme modu, devralma, tekrar gönderme ve uçtan uca cevap.
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.AI.Cluster;
using Demo.Api.Data;
using Demo.Api.Errors;
using Demo.Api.Services;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Demo.Api.Tests;

public sealed class ClusterQueueTests(ApiFixture fixture) : IClassFixture<ApiFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ClusterOptions Home = new() { Enabled = true, Node = "home", Priority = 2, Think = true, Gpu = true };
    private static readonly ClusterOptions Work = new() { Enabled = true, Node = "work", Priority = 1 };

    private async Task<(Guid User, string Token)> User()
    {
        using var scope = fixture.App.Services.CreateScope();
        var auth = scope.ServiceProvider.GetRequiredService<AuthService>();
        var email = $"cluster-{Guid.NewGuid():N}@example.com";
        await auth.Register(new("Cluster user", email, "ClusterPassword123!"), Ct);
        var session = await auth.Login(new(email, "ClusterPassword123!"), Ct);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.Users.Where(u => u.Email == email).Select(u => u.Id).SingleAsync(Ct), session!.AccessToken);
    }

    private async Task<AsyncServiceScope> Empty()
    {
        var scope = fixture.App.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.ExecuteSqlRawAsync("""DELETE FROM "AiClusterJobs"; DELETE FROM "AiClusterNodes";""", Ct);
        return scope;
    }

    private static AiJobSubmit Question(bool think = false, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), new AiChatRequest("Bu ay ne kadar satış yaptık?", "tr", Compute: think ? "gpu" : "cpu", Think: think));

    [Fact]
    public async Task Fast_questions_prefer_the_work_computer_and_thinking_stays_at_home()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var (user, _) = await User();
        await queue.Heartbeat(Home, Ct);
        await queue.Heartbeat(Work, Ct);

        var first = await queue.Submit(Question(), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(Home, Ct)); // left for the idle, preferred computer
        Assert.Equal(first, (await queue.Claim(Work, Ct))!.Id);

        var second = await queue.Submit(Question(), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(Work, Ct)); // full
        Assert.Equal(second, (await queue.Claim(Home, Ct))!.Id);

        var third = await queue.Submit(Question(think: true), user, "Viewer", 0, Ct);
        var view = await queue.Read(third, user, Ct);
        Assert.Equal("queued", view.State);
        Assert.Equal(1, view.Ahead);
        Assert.Null(await queue.Claim(Work, Ct));
        await Assert.ThrowsAsync<BusinessException>(() => queue.Submit(Question(), user, "Viewer", 0, Ct)); // per user limit
    }

    [Fact]
    public async Task A_lost_computer_is_taken_over_and_a_repeated_submission_creates_no_second_job()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var (user, _) = await User();
        await queue.Heartbeat(Home, Ct);
        var submit = Question();
        var id = await queue.Submit(submit, user, "Viewer", 0, Ct);
        Assert.Equal(id, await queue.Submit(submit, user, "Viewer", 0, Ct));

        var lost = (await queue.Claim(Home, Ct))!;
        await db.Database.ExecuteSqlRawAsync("""UPDATE "AiClusterJobs" SET "LeaseUntil"=now()-interval '1 second', "CreatedAt"=now()-interval '1 minute';""", Ct);
        await queue.Heartbeat(Work, Ct);
        var taken = (await queue.Claim(Work, Ct))!;
        Assert.Equal(id, taken.Id);
        await queue.Complete(lost, "{\"answer\":\"stale\"}", Ct); // the old owner can no longer write
        Assert.Equal("running", (await queue.Read(id, user, Ct)).State);
        await queue.Complete(taken, "{\"answer\":\"ok\"}", Ct);
        var done = await queue.Read(id, user, Ct);
        Assert.Equal("done", done.State);
        Assert.Equal("work", done.Node);
        var (other, _) = await User();
        await Assert.ThrowsAsync<BusinessException>(() => queue.Read(id, other, Ct));
    }

    [Fact]
    public async Task Graphics_card_questions_go_only_to_graphics_card_computers()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var (user, _) = await User();
        var noCard = new ClusterOptions { Enabled = true, Node = "no-card", Priority = 1, Capacity = 4 };
        await queue.Heartbeat(noCard, Ct);
        await queue.Heartbeat(Home, Ct);

        var gpu = await queue.Submit(new(Guid.NewGuid(), new AiChatRequest("Bu ay ne kadar satış yaptık?", "tr", Compute: "gpu", Commentary: true)), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(noCard, Ct)); // the card computer is online: left for it
        Assert.Equal(gpu, (await queue.Claim(Home, Ct))!.Id); // not held back by the preferred computer without a card

        var cpu = await queue.Submit(Question(), user, "Viewer", 0, Ct);
        Assert.Equal(cpu, (await queue.Claim(noCard, Ct))!.Id); // processor questions still go anywhere

        // The card computer is full: after 15 seconds the computer without a card helps.
        var waiting = await queue.Submit(new(Guid.NewGuid(), new AiChatRequest("Stok durumu", "tr", Compute: "gpu")), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(noCard, Ct));
        await db.Database.ExecuteSqlRawAsync("""UPDATE "AiClusterJobs" SET "CreatedAt"=now()-interval '16 seconds' WHERE "Id"={0}""", [waiting], Ct);
        Assert.Equal(waiting, (await queue.Claim(noCard, Ct))!.Id);
    }

    [Fact]
    public async Task Graphics_card_questions_go_to_the_card_that_is_writing_fewer_comments()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var (user, _) = await User();
        var work = new ClusterOptions { Enabled = true, Node = "work-card", Priority = 1, Capacity = 4, Gpu = true };
        var home = new ClusterOptions { Enabled = true, Node = "home-card", Priority = 2, Capacity = 4, Gpu = true };
        await queue.Heartbeat(work, Ct);
        await queue.Heartbeat(home, Ct);
        AiJobSubmit Gpu() => new(Guid.NewGuid(), new AiChatRequest("Bu ay ne kadar satış yaptık?", "tr", Compute: "gpu", Commentary: true));

        // Equal load: the preferred work computer takes it. Its data answer is done, its comment is still being written.
        var first = await queue.Submit(Gpu(), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(home, Ct));
        var claimed = (await queue.Claim(work, Ct))!;
        Assert.Equal(first, claimed.Id);
        await queue.Complete(claimed, "{\"answer\":\"Bu ay 5 USD.\",\"commentaryPending\":true}", Ct);
        Assert.Equal(1, (await queue.Nodes(Ct)).Single(n => n.Name == "work-card").Commenting);

        // The work card is busy with that comment, so the next question goes to the idle home card.
        var second = await queue.Submit(Gpu(), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(work, Ct));
        Assert.Equal(second, (await queue.Claim(home, Ct))!.Id);

        // Once the comment is written the work card counts as free again.
        await queue.Commentary(first, "work-card", "{\"answer\":\"Bu ay 5 USD.\",\"commentaryPending\":false}", Ct);
        Assert.Equal(0, (await queue.Nodes(Ct)).Single(n => n.Name == "work-card").Commenting);
        var third = await queue.Submit(Gpu(), user, "Viewer", 0, Ct);
        Assert.Equal(third, (await queue.Claim(work, Ct))!.Id);
    }

    [Fact]
    public async Task Processor_questions_go_to_the_computer_whose_processor_is_least_busy()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var (user, _) = await User();
        var work = new ClusterOptions { Enabled = true, Node = "work-cpu", Priority = 1, Capacity = 4, Gpu = true };
        var home = new ClusterOptions { Enabled = true, Node = "home-cpu", Priority = 2, Capacity = 4, Gpu = true };
        var noCard = new ClusterOptions { Enabled = true, Node = "no-card-cpu", Priority = 3, Capacity = 1 };
        foreach (var node in new[] { work, home, noCard }) await queue.Heartbeat(node, Ct);
        AiJobSubmit Cpu() => new(Guid.NewGuid(), new AiChatRequest("Bu ay ne kadar satış yaptık?", "tr", Compute: "cpu", Commentary: true));

        var first = await queue.Submit(Cpu(), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(noCard, Ct)); // all idle: the preferred computer takes it
        var claimed = (await queue.Claim(work, Ct))!;
        Assert.Equal(first, claimed.Id);
        await queue.Complete(claimed, "{\"answer\":\"Bu ay 5 USD.\",\"compute\":\"cpu\",\"commentaryPending\":true}", Ct);
        Assert.Equal(1, (await queue.Nodes(Ct)).Single(n => n.Name == "work-cpu").CpuLoad);

        // The work processor is writing a comment: the next processor question goes to an idle processor.
        var second = await queue.Submit(Cpu(), user, "Viewer", 0, Ct);
        Assert.Null(await queue.Claim(work, Ct));
        Assert.Equal(second, (await queue.Claim(home, Ct))!.Id);

        // A comment on the graphics card does not make the processor look busy.
        await queue.Commentary(first, "work-cpu", "{\"answer\":\"Bu ay 5 USD.\",\"compute\":\"gpu\",\"commentaryPending\":true}", Ct);
        var row = (await queue.Nodes(Ct)).Single(n => n.Name == "work-cpu");
        Assert.Equal((0, 1), (row.CpuLoad, row.Load));
    }

    [Fact]
    public async Task Graphics_card_questions_are_answered_when_no_card_computer_is_online()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var (user, _) = await User();
        await queue.Heartbeat(Work, Ct);
        var id = await queue.Submit(new(Guid.NewGuid(), new AiChatRequest("Bu ay ne kadar satış yaptık?", "tr", Compute: "gpu")), user, "Viewer", 0, Ct);
        Assert.Equal(id, (await queue.Claim(Work, Ct))!.Id);
    }

    [Fact]
    public async Task Thinking_is_refused_when_no_thinking_computer_is_online()
    {
        await using var scope = await Empty();
        var queue = scope.ServiceProvider.GetRequiredService<AiJobQueue>();
        var (user, _) = await User();
        await queue.Heartbeat(Work, Ct);
        var error = await Assert.ThrowsAsync<BusinessException>(() => queue.Submit(Question(think: true), user, "Viewer", 0, Ct));
        Assert.Equal("clusterNoThinkServer", error.Code);
    }

    private sealed class NoModel : IAiModelClient
    {
        public Task<AiModelTurn> Complete(IReadOnlyList<AiModelMessage> messages, IReadOnlyList<AiToolDefinition> tools, CancellationToken ct) =>
            throw new InvalidOperationException("The fast path must not call the model.");
    }

    [Fact]
    public async Task A_queued_question_is_answered_by_the_background_worker()
    {
        await using var scope = await Empty();
        var (_, token) = await User();
        using var app = fixture.App.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => {
            services.RemoveAll<AiAssistantOptions>();
            services.AddSingleton(new AiAssistantOptions { Enabled = true, Provider = "Ollama", Model = "qwen3:8b", AllowDevelopmentMock = true });
            services.RemoveAll<IAiModelClient>();
            services.AddSingleton<IAiModelClient>(new NoModel());
            services.RemoveAll<ClusterOptions>();
            services.AddSingleton(new ClusterOptions { Enabled = true, Node = "test-node", Priority = 1 });
        }));
        using var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);

        HttpResponseMessage response = null!;
        for (var i = 0; i < 50; i++) // the worker registers itself right after startup
        {
            response = await client.PostAsJsonAsync("/api/ai/jobs", Question(), Ct);
            if (response.StatusCode != HttpStatusCode.ServiceUnavailable) break;
            await Task.Delay(100, Ct);
        }
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        for (var i = 0; i < 100 && job.GetProperty("state").GetString() is "queued" or "running"; i++)
        {
            await Task.Delay(100, Ct);
            job = await client.GetFromJsonAsync<JsonElement>($"/api/ai/jobs/{job.GetProperty("id").GetGuid()}", Ct);
        }
        Assert.Equal("done", job.GetProperty("state").GetString());
        Assert.Equal("test-node", job.GetProperty("node").GetString());
        Assert.StartsWith("Bu ay", job.GetProperty("response").GetProperty("answer").GetString()); // "Önce rakam" cümlesi dönemle başlar
    }
}
