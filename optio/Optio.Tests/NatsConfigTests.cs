using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Optio.Events;
using Optio.Tests.Infrastructure;

namespace Optio.Tests;

/// <summary>The permissions of <c>deploy/nats/nats.conf</c> (optio/docs/producers.md). The
/// feasibility tests of M38 hold more cases. Needs Docker.</summary>
public sealed class NatsConfigTests
{
    private NatsBroker _broker = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        _broker = await NatsBroker.StartAsync();
        await _broker.CreateStreamAsync(NatsBroker.StreamConfig());
    }

    [OneTimeTearDown]
    public async Task StopAsync() => await _broker.DisposeAsync();

    [Test]
    public async Task Producer_publishes_below_its_own_source() =>
        await _broker.PublishAsync("events.custos.1.stockpile.changed", "a"u8.ToArray());

    [Test]
    public async Task Producer_cannot_publish_below_another_source()
    {
        await using var custos = _broker.Connect("custos");

        Assert.That(
            async () =>
                await new NatsJSContext(custos).PublishAsync(
                    "events.other.1.test",
                    "a"u8.ToArray()
                ),
            Throws.InstanceOf<NatsJSPublishNoResponseException>()
        );
    }

    [Test]
    public async Task Producer_cannot_use_the_stream()
    {
        await using var custos = _broker.Connect("custos");

        Assert.That(
            async () => await new NatsJSContext(custos).GetStreamAsync(EventStream.Name),
            Throws.InstanceOf<NatsJSApiNoResponseException>()
        );
    }

    [Test]
    public async Task Optio_publishes_a_reminder_below_its_own_source()
    {
        await using var optio = _broker.Connect("optio");
        await new ReminderPublisher(optio, TimeProvider.System).PublishAsync(
            1,
            2,
            "Reminder: bring shirts",
            "schedule:k7m2q9xa",
            default
        );
        await using var admin = _broker.Connect("admin");
        var stream = await new NatsJSContext(admin).GetStreamAsync(NatsBroker.Stream);
        var subject = "events.optio.1.reminder.sent";

        var message = await stream.GetAsync(new StreamMsgGetRequest { LastBySubj = subject });
        var read = ProducerEvent.Parse(subject, 1, message.Message.Data);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(read?.Kind, Is.EqualTo("reminder"));
            Assert.That(read?.Text, Is.EqualTo("Reminder: bring shirts"));
            Assert.That(read?.Reference, Is.EqualTo("schedule:k7m2q9xa"));
            Assert.That(read?.Policy.Users, Is.EqualTo(new[] { 2UL }));
            Assert.That(read?.Policy.Roles, Is.Empty);
        }
    }

    [Test]
    public async Task Optio_cannot_publish_an_event_of_another_source()
    {
        await using var optio = _broker.Connect("optio");

        Assert.That(
            async () =>
                await new NatsJSContext(optio).PublishAsync(
                    "events.custos.1.stockpile.changed",
                    "a"u8.ToArray()
                ),
            Throws.InstanceOf<NatsJSPublishNoResponseException>()
        );
    }

    [Test]
    public async Task Producer_cannot_publish_a_query_message()
    {
        await using var custos = _broker.Connect("custos");

        Assert.That(
            async () =>
                await new NatsJSContext(custos).PublishAsync("queries.1.2.abc", "a"u8.ToArray()),
            Throws.InstanceOf<NatsJSPublishNoResponseException>()
        );
    }
}
