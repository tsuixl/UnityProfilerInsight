using System;
using Tsui.ProfilerInsight.AI;
using UnityEditor;

namespace Tsui.ProfilerInsight.Settings
{
    internal interface IApiKeyStore
    {
        string Read(AIChannel channel);
        void Write(AIChannel channel, string key);
        void Clear(AIChannel channel);
    }

    internal sealed class EditorPrefsApiKeyStore : IApiKeyStore
    {
        public string Read(AIChannel channel) => EditorPrefs.GetString(PreferenceName(channel), string.Empty);
        public void Write(AIChannel channel, string key) => EditorPrefs.SetString(PreferenceName(channel), key);
        public void Clear(AIChannel channel) => EditorPrefs.DeleteKey(PreferenceName(channel));

        private static string PreferenceName(AIChannel channel) => "Tsui.ProfilerInsight.ApiKey." + channel;
    }

    internal sealed class ApiKeys
    {
        private readonly IApiKeyStore store;
        private readonly Func<string, string> readEnvironment;

        public ApiKeys(IApiKeyStore store, Func<string, string> readEnvironment = null)
        {
            this.store = store;
            this.readEnvironment = readEnvironment ?? Environment.GetEnvironmentVariable;
        }

        public string ReadStored(AIChannel channel) => store.Read(channel);

        public void Save(AIChannel channel, string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                store.Clear(channel);
            else
                store.Write(channel, key.Trim());
        }

        public void Clear(AIChannel channel) => store.Clear(channel);

        public ResolvedApiKey Resolve(AIChannel channel, string environmentVariable)
        {
            if (string.IsNullOrWhiteSpace(environmentVariable))
                return ResolveValue(ReadStored(channel), "API key is not configured.");

            try
            {
                return ResolveValue(readEnvironment(environmentVariable.Trim()),
                    "The configured API key environment variable is not set or is empty.");
            }
            catch (Exception error) when (error is ArgumentException || error is System.Security.SecurityException)
            {
                return new ResolvedApiKey(null, "The configured API key environment variable could not be read.");
            }
        }

        private static ResolvedApiKey ResolveValue(string key, string missingMessage)
        {
            return string.IsNullOrWhiteSpace(key)
                ? new ResolvedApiKey(null, missingMessage)
                : new ResolvedApiKey(key.Trim());
        }
    }
}
