using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Optio.Storage;

namespace Optio.Tests;

/// <summary>The current war from the War API (#270).</summary>
public sealed class CurrentWarTests
{
    private static readonly Guid First = Guid.Parse("8f1a7c2e-1d4b-4e8a-9c3f-2b6d5e7a9f01");
    private static readonly Guid Second = Guid.Parse("1c2d3e4f-5a6b-4c7d-8e9f-0a1b2c3d4e5f");

    [Test]
    public async Task War_is_fresh_for_five_minutes_and_the_last_war_stays_without_an_answer()
    {
        var time = new FakeTimeProvider();
        var api = new WarApi();
        var war = new WarApiCurrentWar(
            api,
            Options.Create(new OptioOptions { WarApiBaseUrl = "http://war.test/" }),
            time,
            NullLogger<WarApiCurrentWar>.Instance
        );

        var none = await war.GetAsync(default);
        time.Advance(TimeSpan.FromMinutes(1));
        api.Answers.Enqueue(Answer(First));
        var first = await war.GetAsync(default);
        api.Answers.Enqueue(Answer(Second));
        time.Advance(TimeSpan.FromMinutes(4));
        var cached = await war.GetAsync(default);
        time.Advance(TimeSpan.FromMinutes(1));
        var second = await war.GetAsync(default);
        time.Advance(TimeSpan.FromMinutes(5));
        var down = await war.GetAsync(default);
        time.Advance(TimeSpan.FromSeconds(59));
        var waits = await war.GetAsync(default);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(none, Is.Null);
            Assert.That(first, Is.EqualTo(First));
            Assert.That(cached, Is.EqualTo(First));
            Assert.That(second, Is.EqualTo(Second));
            Assert.That(down, Is.EqualTo(Second));
            Assert.That(waits, Is.EqualTo(Second));
            Assert.That(api.Paths, Is.All.EqualTo("http://war.test/api/worldconquest/war"));
            Assert.That(api.Paths, Has.Count.EqualTo(4));
        }
    }

    private static HttpResponseMessage Answer(Guid war) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                $$"""{"warId":"{{war}}","warNumber":131,"winner":"NONE"}""",
                Encoding.UTF8,
                "application/json"
            ),
        };

    /// <summary>The War API: it gives the answers in order, then 503.</summary>
    private sealed class WarApi : HttpMessageHandler, IHttpClientFactory
    {
        public Queue<HttpResponseMessage> Answers { get; } = [];

        public List<string> Paths { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Paths.Add(request.RequestUri!.ToString());
            return Task.FromResult(
                Answers.TryDequeue(out var answer)
                    ? answer
                    : new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            );
        }
    }
}
