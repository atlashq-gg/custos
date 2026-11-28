using Optio.Queries;

namespace Optio.Tests;

/// <summary>The conversation of a client and its size.</summary>
public sealed class ConversationTests
{
    private static readonly Exchange First = new([new StoredMessage("user", "How many rifles?")]);
    private static readonly Exchange Second = new([new StoredMessage("user", "And shirts?")]);

    [Test]
    public void Append_keeps_each_exchange_and_takes_the_new_size()
    {
        var conversation = Conversation.Append(
            Conversation.Append(null, First, 1000),
            Second,
            2500
        );

        using (Assert.EnterMultipleScope())
        {
            Assert.That(conversation.Exchanges, Is.EqualTo(new[] { First, Second }));
            Assert.That(conversation.Context, Is.EqualTo(2500));
        }
    }

    [Test]
    public void Append_without_a_size_keeps_the_old_size()
    {
        var old = Conversation.Append(null, First, 1000);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Conversation.Append(old, Second, null).Context, Is.EqualTo(1000));
            Assert.That(Conversation.Append(null, Second, null).Context, Is.Zero);
        }
    }

    [Test]
    public void Conversation_larger_than_the_broker_takes_gives_no_json()
    {
        var large = new Exchange([
            new StoredMessage("user", new string('a', Conversation.MaxBytes)),
        ]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(Conversation.Append(null, First, 10).ToJson(), Is.Not.Null);
            Assert.That(Conversation.Append(null, large, 10).ToJson(), Is.Null);
        }
    }
}
