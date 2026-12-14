// Ekran kartı sırasının testleri: kart aynı anda 4 isteği işler ve işlemci sırasından ayrıdır.
using System.Text.Json;
using Demo.Api.AI;
using Demo.Api.AI.Knowledge;
using Demo.Api.Errors;

namespace Demo.Api.Tests;

public sealed class GpuGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_graphics_card_gate_runs_four_at_once_and_queues_the_fifth()
    {
        var gpu = new GpuModelGate();
        var leases = new List<IDisposable>();
        for (var i = 0; i < 4; i++) leases.Add(await gpu.Gate.Enter(Ct));
        var fifth = gpu.Gate.Enter(Ct);
        await Task.Delay(50, Ct);
        Assert.False(fifth.IsCompleted);
        leases[0].Dispose();
        (await fifth).Dispose();
        foreach (var lease in leases) lease.Dispose();
        Assert.Equal(0, gpu.Gate.Pending);
    }

    [Fact]
    public void The_processor_gate_still_allows_at_most_two()
    {
        Assert.Throws<InvalidOperationException>(() => new LocalModelGate(3, 8));
        Assert.Throws<InvalidOperationException>(() => new GpuModelGate(9));
    }

    [Fact]
    public async Task A_graphics_card_request_does_not_wait_for_the_busy_processor_queue()
    {
        var cpu = new LocalModelGate(1, 1);
        using var busy = await cpu.Enter(Ct); // the processor is answering another question
        var settings = new AiAssistantOptions { Enabled = true, Provider = "Ollama", AllowDevelopmentMock = true, Model = "qwen3:1.7b", TimeoutSeconds = 30, OllamaGpuEndpoint = "http://host.docker.internal:11434" };
        var body = JsonSerializer.Serialize(new { done = true, done_reason = "stop", prompt_eval_count = 10, eval_count = 5, message = new { role = "assistant", content = "{\"answer\":\"Tamam.\",\"language\":\"tr\"}" } });
        using var transport = new ResponsesTransport(_ => ResponsesTransport.Json(body));
        using var http = new HttpClient(transport);
        var client = new OllamaModelClient(settings, http, gate: cpu, gpuGate: new GpuModelGate());
        OllamaCompute.Current = "gpu";
        try
        {
            var turn = await client.Complete([new("system", "language=tr"), new("user", "Merhaba")], [], Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Assert.Equal("Tamam.", turn.Answer);
            Assert.StartsWith("http://host.docker.internal:11434", transport.Endpoint!.ToString());
            // İşlemci isteği ise dolu işlemci sırasına girer ve sıra sınırı aşılınca reddedilir.
            OllamaCompute.Current = "cpu";
            using var queued = new CancellationTokenSource();
            var waiting = client.Complete([new("user", "Merhaba")], [], queued.Token);
            var error = await Assert.ThrowsAsync<BusinessException>(() => client.Complete([new("user", "Merhaba")], [], Ct));
            Assert.Equal("aiBusy", error.Code);
            queued.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally { OllamaCompute.Current = null; }
    }
}
