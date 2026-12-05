using Stateflows.Common;

namespace StateMachine.IntegrationTests.Tests
{
    [TestClass]
    public class NotificationTopicsTests
    {
        [TestMethod]
        [DataRow("*", "", true)]
        [DataRow("*", "a:b:c", true)]
        [DataRow("orders:*", "orders", true)]
        [DataRow("orders:*", "orders:created:now", true)]
        [DataRow("orders:*", "order", false)]
        [DataRow("orders:##", "orders:a:b", true)]
        [DataRow("orders:##", "orders:a", false)]
        [DataRow("orders:##", "orders:a:b:c", false)]
        [DataRow("foo:+", "foo", false)]
        [DataRow("foo:+", "foo:a:b", true)]
        [DataRow("a:*:c", "a:c", true)]
        [DataRow("a:*:c", "a:b:d:c", true)]
        [DataRow("a:+:c", "a:c", false)]
        [DataRow("a:+:c", "a:b:c", true)]
        [DataRow("#", "", false)]
        [DataRow("#", "a", true)]
        [DataRow("##", "a:b", true)]
        [DataRow("##", "a:b:c", false)]
        [DataRow("*:*:+:*", "", false)]
        [DataRow("*:*:+:*", "x", true)]
        [DataRow("+:a:+", "x:a:y:z", true)]
        [DataRow("+:a:+", "a:y", false)]
        [DataRow("Order", "order", false)]
        [DataRow(" a ", " a ", true)]
        [DataRow(" a ", "a", false)]
        public void MatchesGrammar(string pattern, string topic, bool expected)
        {
            NotificationTopics.ValidatePattern(pattern);
            NotificationTopics.ValidateTopic(topic);
            var compiled = NotificationTopics.ParsePattern(pattern);
            var parsedTopic = NotificationTopics.ParseTopic(topic);

            Assert.AreEqual(expected, NotificationTopics.Matches(pattern, topic));
            Assert.AreEqual(expected, compiled.MatchesTopic(topic));
            Assert.AreEqual(expected, compiled.MatchesParsedTopic(parsedTopic));
        }

        [TestMethod]
        [DataRow("")]
        [DataRow(":a")]
        [DataRow("a:")]
        [DataRow("a::b")]
        [DataRow("a#")]
        [DataRow("#a")]
        [DataRow("**")]
        [DataRow("++")]
        [DataRow("#+")]
        [DataRow("x*y")]
        [DataRow("{id}")]
        [DataRow("a}")]
        public void InvalidPatternsThrow(string pattern)
        {
            Assert.Throws<ArgumentException>(() => NotificationTopics.ValidatePattern(pattern));
            Assert.Throws<ArgumentException>(() => NotificationTopics.ParsePattern(pattern));
            Assert.Throws<ArgumentException>(() => NotificationTopics.Matches(pattern, "a"));
        }

        [TestMethod]
        [DataRow(":a")]
        [DataRow("a:")]
        [DataRow("a::b")]
        [DataRow("a#")]
        [DataRow("*")]
        [DataRow("+")]
        [DataRow("{id}")]
        [DataRow("a}")]
        public void InvalidTopicsThrow(string topic)
        {
            Assert.Throws<ArgumentException>(() => NotificationTopics.ValidateTopic(topic));
            Assert.Throws<ArgumentException>(() => NotificationTopics.ParseTopic(topic));
            Assert.Throws<ArgumentException>(() => NotificationTopics.Matches("*", topic));
            Assert.Throws<ArgumentException>(() => NotificationTopics.ParsePattern("*").MatchesTopic(topic));
        }

        [TestMethod]
        public void NullArgumentsAreNotDefaults()
        {
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.ValidatePattern(null!));
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.ParsePattern(null!));
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.ValidateTopic(null!));
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.ParseTopic(null!));
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.Matches(null!, ""));
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.Matches("*", null!));
            Assert.Throws<ArgumentNullException>(() => NotificationTopics.ParsePattern("*").MatchesParsedTopic(null!));
        }

        [TestMethod]
        public void CompiledValuesCanBeReusedAcrossBucketsAndTopics()
        {
            var first = NotificationTopics.ParsePattern("a:*:z");
            var second = NotificationTopics.ParsePattern("a:+:z");
            var shortTopic = NotificationTopics.ParseTopic("a:z");
            var longTopic = NotificationTopics.ParseTopic("a:b:z");

            Assert.IsTrue(first.MatchesParsedTopic(shortTopic));
            Assert.IsFalse(second.MatchesParsedTopic(shortTopic));
            Assert.IsTrue(first.MatchesParsedTopic(longTopic));
            Assert.IsTrue(second.MatchesParsedTopic(longTopic));
            Assert.IsFalse(first.MatchesTopic("a:b"));
        }

        [TestMethod]
        public void ManyAmbiguousWildcardsDoNotRequireBacktracking()
        {
            var pattern = string.Join(":", Enumerable.Repeat("*:a", 80)) + ":missing";
            var topic = string.Join(":", Enumerable.Repeat("a", 160));
            Assert.IsFalse(NotificationTopics.ParsePattern(pattern).MatchesTopic(topic));
        }
    }
}
