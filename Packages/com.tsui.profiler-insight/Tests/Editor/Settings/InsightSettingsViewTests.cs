using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Settings;
using Tsui.ProfilerInsight.Tests.Preview;
using Tsui.ProfilerInsight.UI.Views;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.Tests.Settings
{
    internal sealed class InsightSettingsViewTests
    {
        private const string LegacyWindowName = "Tsui.ProfilerInsight.Tests.Settings.InsightSettingsTestWindow";

        [Test]
        public void BuildsAllSectionsAndMasksBothApiKeys()
        {
            using var view = Create(new InsightSettingsValues(), () => { }, () => { });
            var sections = view.Element.Query<Foldout>().ToList().Select(section => section.text);
            var passwordFields = view.Element.Query<TextField>().ToList().Where(field => field.isPasswordField);

            Assert.That(sections, Is.EqualTo(new[]
            {
                "Detection", "Storage", "AI", "Claude Code CLI", "Codex CLI", "DeepSeek API", "Advanced",
                "OpenAI Compatible API", "Advanced"
            }));
            Assert.That(passwordFields.Count(), Is.EqualTo(2));
            Assert.That(view.Element.Query<Button>().ToList().Any(button => button.text == "Fetch Models"), Is.False);
            Assert.That(view.Element.Query<PopupField<AIModelInfo>>().ToList(), Has.Count.EqualTo(4));
            // DropdownField 继承自 PopupField<string>，只统计 Reasoning Effort 字段。
            Assert.That(view.Element.Query<PopupField<string>>().ToList().Count(field => field.label == "Reasoning Effort"),
                Is.EqualTo(4));
            Assert.That(passwordFields.Select(field => field.labelElement.style.width.value),
                Is.All.EqualTo(Model(view, "Claude Code CLI").labelElement.style.width.value));
        }

        [Test]
        public void ChangingAFieldSavesTheNewValueAndRejectsInvalidNumbers()
        {
            var settings = new InsightSettingsValues();
            var saves = 0;
            var applied = 0;
            using var view = Create(settings, () => saves++, () => applied++);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                var threshold = view.Element.Q<FloatField>("fixed-threshold");
                Assert.That(threshold.panel, Is.Not.Null);

                threshold.value = 65;
                Assert.That(settings.fixedThresholdMs, Is.EqualTo(65));
                Assert.That(saves, Is.EqualTo(1));
                Assert.That(applied, Is.EqualTo(1));

                threshold.value = 0;
                Assert.That(threshold.value, Is.EqualTo(65));
                Assert.That(settings.fixedThresholdMs, Is.EqualTo(65));
                Assert.That(saves, Is.EqualTo(1));
                Assert.That(applied, Is.EqualTo(1));
                Assert.That(view.Element.Query<HelpBox>().ToList().Any(box =>
                    box.messageType == HelpBoxMessageType.Warning && box.style.display.value == DisplayStyle.Flex), Is.True);
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
                // 清理旧版测试窗口类型留下的位置记录。
                foreach (var suffix in new[] { "x", "y", "w", "h", "z" })
                {
                    EditorPrefs.DeleteKey(LegacyWindowName + suffix);
                }
            }
        }

        [UnityTest]
        public IEnumerator LoadsOrderedModelsAndKeepsSavedModelsVisible()
        {
            var settings = new InsightSettingsValues { claudeModel = "saved-model", deepSeekModel = "" };
            var claude = new FakeProvider(AIChannel.ClaudeCli, new AIModelInfo("second"), new AIModelInfo("first"));
            var deepSeek = new FakeProvider(AIChannel.DeepSeek, new AIModelInfo("api-model"));
            var keys = CreateKeys();
            keys.Save(AIChannel.DeepSeek, "test-key");
            using var view = Create(settings, () => Assert.Fail("Loading models must preserve saved models."), () => { },
                keys, claude, deepSeek);

            yield return WaitForRefresh(view);

            var cliModel = Model(view, "Claude Code CLI");
            Assert.That(ChoiceLabels(cliModel), Is.EqualTo(new[] { "Default", "second", "first", "saved-model", "Custom…" }));
            Assert.That(cliModel.value.Id, Is.EqualTo("saved-model"));
            var apiModel = Model(view, "DeepSeek API");
            Assert.That(ChoiceLabels(apiModel), Is.EqualTo(new[] { "api-model", OpenAICompatibleProvider.DefaultDeepSeekModel, "Custom…" }));
            Assert.That(apiModel.value.Id, Is.EqualTo(OpenAICompatibleProvider.DefaultDeepSeekModel));
            Assert.That(settings.deepSeekModel, Is.Empty);
        }

        [UnityTest]
        public IEnumerator SavesCatalogAndCustomModelsAndIgnoresBlankCustomInput()
        {
            var settings = new InsightSettingsValues();
            var saves = 0;
            using var view = Create(settings, () => saves++, () => { }, null,
                new FakeProvider(AIChannel.ClaudeCli, new AIModelInfo("catalog-model")));
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                yield return WaitForRefresh(view);

                var model = Model(view, "Claude Code CLI");
                var custom = Section(view, "Claude Code CLI").Query<TextField>().ToList().Single(field => field.label == "Custom Model");
                model.value = model.choices[1];
                Assert.That(settings.claudeModel, Is.EqualTo("catalog-model"));
                Assert.That(saves, Is.EqualTo(1));

                model.value = model.choices.Last();
                Assert.That(custom.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(custom.value, Is.Empty);
                Assert.That(custom.isDelayed, Is.True);
                Assert.That(settings.claudeModel, Is.EqualTo("catalog-model"));
                Assert.That(saves, Is.EqualTo(1));

                custom.value = "  local-model  ";
                Assert.That(settings.claudeModel, Is.EqualTo("local-model"));
                Assert.That(model.value.Id, Is.EqualTo("local-model"));
                Assert.That(ChoiceLabels(model), Is.EqualTo(new[] { "Default", "catalog-model", "local-model", "Custom…" }));
                Assert.That(custom.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(saves, Is.EqualTo(2));

                model.value = model.choices.Last();
                custom.value = "   ";
                Assert.That(model.value.Id, Is.EqualTo("local-model"));
                Assert.That(settings.claudeModel, Is.EqualTo("local-model"));
                Assert.That(custom.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(saves, Is.EqualTo(2));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator UpdatesEffortChoicesForSelectedModelAndClearsAnUnsupportedEffort()
        {
            var settings = new InsightSettingsValues { codexModel = "first-model", codexEffort = "xhigh" };
            var saves = 0;
            var provider = new FakeProvider(AIChannel.CodexCli,
                new AIModelInfo("first-model", "low", new[] { "low", "high" }),
                new AIModelInfo("second-model", "medium", new[] { "medium", "xhigh" }));
            using var view = Create(settings, () => saves++, () => { }, null, provider);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                yield return WaitForRefresh(view);

                var effort = Effort(view, "Codex CLI");
                Assert.That(ChoiceLabels(effort), Is.EqualTo(new[] { "Default (low)", "low", "high" }));
                Assert.That(effort.value, Is.Empty);
                Assert.That(settings.codexEffort, Is.Empty);
                Assert.That(saves, Is.EqualTo(1));

                var model = Model(view, "Codex CLI");
                model.value = model.choices.Single(choice => choice.Id == "second-model");
                Assert.That(ChoiceLabels(effort), Is.EqualTo(new[] { "Default (medium)", "medium", "xhigh" }));
                effort.value = "xhigh";
                Assert.That(settings.codexEffort, Is.EqualTo("xhigh"));
                Assert.That(saves, Is.EqualTo(3));

                model.value = model.choices[0];
                Assert.That(ChoiceLabels(effort), Is.EqualTo(new[] { "Default", "low", "medium", "high", "xhigh" }));
                Assert.That(effort.value, Is.EqualTo("xhigh"));
                Assert.That(settings.codexModel, Is.Empty);
                Assert.That(saves, Is.EqualTo(4));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator GatesCatalogLoadingAndKeepsFallbackEffortsWithoutAModelList()
        {
            var settings = new InsightSettingsValues
            {
                claudeEffort = "extra",
                openAICompatibleBaseUrl = "https://example.invalid/v1"
            };
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Availability = AIAvailability.NotSignedIn };
            var deepSeek = new FakeProvider(AIChannel.DeepSeek);
            var compatible = new FakeProvider(AIChannel.OpenAICompatible, new AIModelInfo("api-model"))
            {
                Availability = AIAvailability.NotConfigured
            };
            var keys = CreateKeys();
            keys.Save(AIChannel.OpenAICompatible, "test-key");
            using var view = Create(settings, () => Assert.Fail("Unknown efforts must be preserved."), () => { },
                keys, claude, deepSeek, compatible);

            yield return WaitForRefresh(view);

            Assert.That(claude.FetchCount, Is.Zero);
            Assert.That(deepSeek.FetchCount, Is.Zero);
            Assert.That(compatible.FetchCount, Is.EqualTo(1));
            Assert.That(compatible.FetchTimeout, Is.EqualTo(TimeSpan.FromSeconds(30)));
            Assert.That(ChoiceLabels(Model(view, "OpenAI Compatible API")), Is.EqualTo(new[] { "Not set", "api-model", "Custom…" }));
            Assert.That(Model(view, "OpenAI Compatible API").value.Id, Is.Empty);
            var effort = Effort(view, "Claude Code CLI");
            Assert.That(ChoiceLabels(effort), Is.EqualTo(new[] { "Default", "low", "medium", "high", "xhigh", "extra" }));
            Assert.That(effort.value, Is.EqualTo("extra"));
            Assert.That(ModelStatus(view, "Claude Code CLI"), Is.Empty);
            Assert.That(ModelStatus(view, "DeepSeek API"), Is.Empty);

            settings.openAICompatibleBaseUrl = " ";
            yield return WaitForRefresh(view);

            Assert.That(compatible.FetchCount, Is.EqualTo(1));
            Assert.That(ChoiceLabels(Model(view, "OpenAI Compatible API")), Is.EqualTo(new[] { "Not set", "Custom…" }));
            Assert.That(ModelStatus(view, "OpenAI Compatible API"), Is.Empty);
        }

        [UnityTest]
        public IEnumerator ExpandsAdvancedForConfiguredEnvironmentAndDisablesTheStoredKeyField()
        {
            var settings = new InsightSettingsValues
            {
                deepSeekKeyEnvironmentVariable = "TEST_DEEPSEEK_KEY",
                openAICompatibleBaseUrl = "https://example.invalid/v1"
            };
            var saves = 0;
            var compatible = new FakeProvider(AIChannel.OpenAICompatible, new AIModelInfo("api-model"));
            var keys = new ApiKeys(new MemoryApiKeyStore(), name => name == "TEST_OPENAI_KEY" ? "test-key" : null);
            using var view = Create(settings, () => saves++, () => { }, keys, compatible);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);

                yield return WaitForRefresh(view);
                Assert.That(compatible.FetchCount, Is.Zero);
                var deepSeek = Section(view, "DeepSeek API");
                var openAI = Section(view, "OpenAI Compatible API");
                Assert.That(Advanced(view, "DeepSeek API").value, Is.True);
                Assert.That(deepSeek.Query<TextField>().ToList().Single(field => field.isPasswordField).enabledSelf, Is.False);
                var advanced = Advanced(view, "OpenAI Compatible API");
                var key = openAI.Query<TextField>().ToList().Single(field => field.isPasswordField);
                Assert.That(advanced.value, Is.False);
                Assert.That(key.enabledSelf, Is.True);

                advanced.value = true;
                var environment = advanced.Query<TextField>().ToList().Single(field => field.label == "Environment Variable");
                environment.value = "TEST_OPENAI_KEY";
                Assert.That(key.enabledSelf, Is.False);
                Assert.That(settings.openAICompatibleKeyEnvironmentVariable, Is.EqualTo("TEST_OPENAI_KEY"));
                Assert.That(saves, Is.EqualTo(1));

                var model = Model(view, "OpenAI Compatible API");
                var stopwatch = Stopwatch.StartNew();
                while (model.choices.Count < 3 && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
                    yield return null;
                Assert.That(ChoiceLabels(model), Is.EqualTo(new[] { "Not set", "api-model", "Custom…" }),
                    $"模型目录状态 {ModelStatus(view, "OpenAI Compatible API")}");
                Assert.That(compatible.FetchCount, Is.EqualTo(1));

                environment.value = "";
                Assert.That(key.enabledSelf, Is.True);
                Assert.That(ChoiceLabels(model), Is.EqualTo(new[] { "Not set", "Custom…" }));
                Assert.That(saves, Is.EqualTo(2));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator ShowsProviderAndGenericLoadFailuresAndAnEmptyCatalogMessage()
        {
            var keys = CreateKeys();
            keys.Save(AIChannel.DeepSeek, "test-key");
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Error = new AIProviderException("Model list unavailable.") };
            var codex = new FakeProvider(AIChannel.CodexCli) { Error = new InvalidOperationException("Internal detail.") };
            using var view = Create(new InsightSettingsValues { claudeModel = "saved-model" }, () => { }, () => { }, keys,
                claude, codex, new FakeProvider(AIChannel.DeepSeek));

            yield return WaitForRefresh(view);

            Assert.That(ModelStatus(view, "Claude Code CLI"), Is.EqualTo("Model list unavailable."));
            Assert.That(ChoiceLabels(Model(view, "Claude Code CLI")), Is.EqualTo(new[] { "Default", "saved-model", "Custom…" }));
            Assert.That(ModelStatus(view, "Codex CLI"), Is.EqualTo("Could not load models."));
            Assert.That(ModelStatus(view, "DeepSeek API"), Is.EqualTo("No models were returned. Choose Custom… to enter a model."));
        }

        private static IEnumerator WaitForRefresh(InsightSettingsView view)
        {
            var refresh = view.RefreshStatuses();
            var stopwatch = Stopwatch.StartNew();
            while (!refresh.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
                yield return null;

            var statuses = view.Element.Query<Label>().ToList()
                .Where(label => label.name == "channel-status" || label.name == "model-status")
                .Select(label => $"{label.name}={label.text}");
            Assert.That(refresh.IsCompleted, Is.True, $"刷新超时。任务状态 {refresh.Status}。{string.Join(" | ", statuses)}");
            refresh.GetAwaiter().GetResult();
        }

        private static Foldout Section(InsightSettingsView view, string title) =>
            view.Element.Query<Foldout>().ToList().Single(section => section.text == title);

        // 查询起点自身也会被匹配，因此用 Query 并按标题筛选分节内的 Advanced 折叠。
        private static Foldout Advanced(InsightSettingsView view, string title) =>
            Section(view, title).Query<Foldout>().ToList().Single(section => section.text == "Advanced");

        private static PopupField<AIModelInfo> Model(InsightSettingsView view, string title) =>
            Section(view, title).Q<PopupField<AIModelInfo>>();

        private static PopupField<string> Effort(InsightSettingsView view, string title) =>
            Section(view, title).Q<PopupField<string>>();

        private static string ModelStatus(InsightSettingsView view, string title) =>
            Section(view, title).Q<Label>("model-status").text;

        private static string[] ChoiceLabels<T>(PopupField<T> field) =>
            field.choices.Select(field.formatListItemCallback).ToArray();

        private static ApiKeys CreateKeys() => new ApiKeys(new MemoryApiKeyStore(), _ => null);

        private static InsightSettingsView Create(InsightSettingsValues settings, Action save, Action applyDetection,
            ApiKeys keys = null, params FakeProvider[] providers)
        {
            return new InsightSettingsView(settings, keys ?? CreateKeys(), save, applyDetection, channel =>
                providers.FirstOrDefault(provider => provider.Channel == channel) ??
                new FakeProvider(channel) { Availability = AIAvailability.NotConfigured });
        }

        private sealed class FakeProvider : IAIProvider, IAIModelCatalogSource
        {
            private readonly AIModelCatalog catalog;

            public FakeProvider(AIChannel channel, params AIModelInfo[] models)
            {
                Channel = channel;
                catalog = new AIModelCatalog(models);
            }

            public AIChannel Channel { get; }
            public string DisplayName => Channel.ToString();
            public AIAvailability Availability { get; set; } = AIAvailability.Available;
            public IReadOnlyList<string> Efforts { get; } = new[] { "low", "medium", "high", "xhigh" };
            public Exception Error { get; set; }
            public int FetchCount { get; private set; }
            public TimeSpan FetchTimeout { get; private set; }

            public AIProviderStatus GetStatus(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                return new AIProviderStatus(Availability, Availability.ToString());
            }

            public AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                FetchCount++;
                FetchTimeout = timeout;
                if (Error != null)
                    throw Error;
                return catalog;
            }

            public string Request(string prompt, string model, string effort, TimeSpan timeout, CancellationToken cancellation) =>
                throw new AssertionException("Unexpected analysis request.");
        }
    }
}
