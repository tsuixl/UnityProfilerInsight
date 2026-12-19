using System.Collections.Generic;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Settings;

namespace Tsui.ProfilerInsight.Tests.Settings
{
    internal sealed class MemoryApiKeyStore : IApiKeyStore
    {
        private readonly Dictionary<AIChannel, string> keys = new Dictionary<AIChannel, string>();

        public string Read(AIChannel channel) => keys.TryGetValue(channel, out var key) ? key : null;
        public void Write(AIChannel channel, string key) => keys[channel] = key;
        public void Clear(AIChannel channel) => keys.Remove(channel);
    }

    internal sealed class ApiKeysTests
    {
        [Test]
        public void EnvironmentVariableTakesPriorityOverTheStoredKey()
        {
            var nameRead = string.Empty;
            var keys = new ApiKeys(new MemoryApiKeyStore(), name =>
            {
                nameRead = name;
                return " fake-environment-key ";
            });
            keys.Save(AIChannel.DeepSeek, "fake-stored-key");

            Assert.That(keys.Resolve(AIChannel.DeepSeek, " TEST_DEEPSEEK_KEY ").Value, Is.EqualTo("fake-environment-key"));
            Assert.That(nameRead, Is.EqualTo("TEST_DEEPSEEK_KEY"));
            Assert.That(keys.ReadStored(AIChannel.DeepSeek), Is.EqualTo("fake-stored-key"));
        }

        [Test]
        public void MissingEnvironmentVariableDoesNotUseTheStoredKey()
        {
            var keys = new ApiKeys(new MemoryApiKeyStore(), _ => null);
            keys.Save(AIChannel.DeepSeek, "fake-stored-key");
            var missing = keys.Resolve(AIChannel.DeepSeek, "TEST_MISSING_KEY");

            Assert.That(missing.Value, Is.Null);
            Assert.That(missing.ConfigurationError, Does.Contain("environment variable is not set").And.Not.Contain("fake-stored-key"));
        }

        [Test]
        public void KeysAreStoredAndClearedIndependentlyPerChannel()
        {
            var keys = new ApiKeys(new MemoryApiKeyStore(), _ => throw new AssertionException("Unexpected environment lookup."));
            keys.Save(AIChannel.DeepSeek, " fake-deepseek-key ");
            keys.Save(AIChannel.OpenAICompatible, "fake-compatible-key");
            Assert.That(keys.Resolve(AIChannel.DeepSeek, null).Value, Is.EqualTo("fake-deepseek-key"));

            keys.Clear(AIChannel.DeepSeek);

            Assert.That(keys.Resolve(AIChannel.DeepSeek, null).Value, Is.Null);
            Assert.That(keys.Resolve(AIChannel.OpenAICompatible, null).Value, Is.EqualTo("fake-compatible-key"));
            keys.Save(AIChannel.OpenAICompatible, " ");
            Assert.That(keys.ReadStored(AIChannel.OpenAICompatible), Is.Null);
        }
    }
}
