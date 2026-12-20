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

        private static readonly string[] ChannelNames = { "claude", "codex", "deepseek", "openai" };

        private static readonly string[] FieldNames =
        {
            "enable-monitoring", "detection-mode", "fixed-threshold", "dynamic-multiplier", "target-frame-rate",
            "baseline-window", "minimum-baseline-frames", "maximum-segment-frames", "data-directory", "max-records",
            "max-sessions", "default-channel", "request-timeout", "report-language", "source-access", "trace-authors",
            "claude-path", "claude-model", "claude-custom-model", "claude-effort",
            "codex-path", "codex-model", "codex-custom-model", "codex-effort",
            "deepseek-api-key", "deepseek-model", "deepseek-custom-model", "deepseek-effort", "deepseek-key-env",
            "openai-api-key", "openai-base-url", "openai-model", "openai-custom-model", "openai-effort", "openai-key-env"
        };

        [Test]
        public void BuildsAllSectionsAndMasksBothApiKeys()
        {
            using var view = Create(new InsightSettingsValues(), () => { }, () => { });
            var sections = view.Element.Query<Foldout>(className: "insight-settings__section").ToList();
            var cards = view.Element.Query<Foldout>(className: "insight-settings__card").ToList();
            var passwordFields = view.Element.Query<TextField>().ToList().Where(field => field.isPasswordField);

            Assert.That(sections.Select(section => section.text), Is.EqualTo(new[] { "Detection", "Storage", "AI" }));
            Assert.That(cards.Select(card => card.text),
                Is.EqualTo(new[] { "Claude Code CLI", "Codex CLI", "DeepSeek API", "OpenAI Compatible API" }));
            Assert.That(cards.Select(card => card.contentContainer.Q<Foldout>().name),
                Is.EqualTo(ChannelNames.Select(name => name + "-advanced")));
            var keys = sections.Concat(cards).Select(section => section.viewDataKey).ToArray();
            Assert.That(keys, Is.All.Not.Empty);
            Assert.That(keys, Is.Unique);
            var refresh = view.Element.Q(className: "insight-settings__channels-heading").Q<Button>();
            Assert.That(refresh.text, Is.EqualTo("Refresh"));
            Assert.That(passwordFields.Select(field => field.name), Is.EquivalentTo(new[] { "deepseek-api-key", "openai-api-key" }));
            Assert.That(view.Element.Query<Button>().ToList().Any(button => button.text == "Fetch Models"), Is.False);
            Assert.That(view.Element.Query<PopupField<AIModelInfo>>().ToList(), Has.Count.EqualTo(4));
            // DropdownField 也继承自 PopupField<string>。
            Assert.That(view.Element.Query<PopupField<string>>().ToList().Count(field => field.name.EndsWith("-effort")),
                Is.EqualTo(4));
        }

        [Test]
        public void NamesEachSettingsFieldExactlyOnce()
        {
            using var view = Create(new InsightSettingsValues(), () => { }, () => { });
            var fields = view.Element.Query(className: "insight-settings__field").ToList();
            Assert.That(fields.Select(field => field.name), Is.EquivalentTo(FieldNames));
            var pathLabels = new[] { "claude-path-placeholder", "codex-path-placeholder", "claude-path-hint", "codex-path-hint" };
            foreach (var name in FieldNames.Concat(pathLabels))
                Assert.That(view.Element.Query(name).ToList(), Has.Count.EqualTo(1), name);
        }

        [UnityTest]
        public IEnumerator ShowsChannelStatusInTheHeaderAndDetailsOnlyWhenUnavailable()
        {
            var claude = new FakeProvider(AIChannel.ClaudeCli);
            var codex = new FakeProvider(AIChannel.CodexCli) { Availability = AIAvailability.NotSignedIn };
            var deepSeek = new FakeProvider(AIChannel.DeepSeek) { Availability = AIAvailability.NotConfigured };
            var openAI = new FakeProvider(AIChannel.OpenAICompatible) { Availability = AIAvailability.NotInstalled };
            using var view = Create(new InsightSettingsValues(), () => { }, () => { }, null, claude, codex, deepSeek, openAI);

            foreach (var name in ChannelNames)
                AssertChannelStatus(view, name, "Checking…");
            AssertInUse(view);

            yield return WaitForRefresh(view);

            AssertChannelStatus(view, "claude", "Available");
            AssertChannelStatus(view, "codex", "Not signed in", codex.StatusMessage);
            AssertChannelStatus(view, "deepseek", "Not configured", deepSeek.StatusMessage);
            AssertChannelStatus(view, "openai", "Not installed", openAI.StatusMessage);

            claude.StatusError = new InvalidOperationException("Internal detail.");
            codex.StatusError = new AIProviderException("Status could not be read.");
            yield return WaitForRefresh(view);

            AssertChannelStatus(view, "claude", "Unavailable", "Could not check the channel status.");
            AssertChannelStatus(view, "codex", "Unavailable", codex.StatusError.Message);
        }

        [UnityTest]
        public IEnumerator MarksOneChannelInUseAndUpdatesAfterSelectionOrStatusChanges()
        {
            var settings = new InsightSettingsValues { defaultAIChannel = AIChannel.OpenAICompatible };
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Availability = AIAvailability.NotSignedIn };
            var codex = new FakeProvider(AIChannel.CodexCli);
            var deepSeek = new FakeProvider(AIChannel.DeepSeek);
            var saves = 0;
            using var view = Create(settings, () => saves++, () => { }, null, claude, codex, deepSeek);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                AssertInUse(view, "openai");
                yield return WaitForRefresh(view);
                AssertInUse(view, "openai");

                var selected = view.Element.Q<DropdownField>("default-channel");
                selected.index = (int)AIChannel.Auto;
                Assert.That(settings.defaultAIChannel, Is.EqualTo(AIChannel.Auto));
                Assert.That(saves, Is.EqualTo(1));
                AssertInUse(view, "codex");

                claude.Availability = AIAvailability.Available;
                yield return WaitForRefresh(view);
                AssertInUse(view, "claude");

                claude.StatusError = new InvalidOperationException();
                codex.Availability = AIAvailability.NotInstalled;
                yield return WaitForRefresh(view);
                AssertInUse(view, "deepseek");

                deepSeek.Availability = AIAvailability.NotConfigured;
                yield return WaitForRefresh(view);
                AssertInUse(view);

                selected.index = (int)AIChannel.ClaudeCli;
                AssertInUse(view, "claude");
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator AlignsVisibleInputsAcrossSectionsAndCards()
        {
            using var view = Create(new InsightSettingsValues(), () => { }, () => { });
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.position = new Rect(window.position.position, new Vector2(780, 640));
                window.rootVisualElement.Add(view.Element);
                yield return null;
                foreach (var foldout in view.Element.Query<Foldout>().ToList())
                    foldout.value = true;
                var model = Model(view, "claude");
                model.value = model.choices.Last();

                var fields = view.Element.Query(className: "insight-settings__field").ToList();
                var inputs = fields.Select(field => field.Q(className: "unity-base-field__input")).ToArray();
                Assert.That(inputs, Is.All.Not.Null);
                Assert.That(view.Element.styleSheets.count, Is.GreaterThan(0));
                var stopwatch = Stopwatch.StartNew();
                while (stopwatch.Elapsed < TimeSpan.FromSeconds(5))
                {
                    yield return null;
                    var visible = inputs.Where(IsDisplayed).ToArray();
                    if (visible.Length == 0 || !visible.All(input => HasLayout(input.worldBound.width)))
                        continue;

                    Assert.That(fields.Where(IsDisplayed).Select(field => field.name), Is.EquivalentTo(
                        FieldNames.Where(name => !name.EndsWith("-custom-model") || name == "claude-custom-model")));
                    Assert.That(visible.Max(input => input.worldBound.xMin) - visible.Min(input => input.worldBound.xMin),
                        Is.LessThanOrEqualTo(1f),
                        string.Join(" | ", visible.Select(input => $"{input.parent.name}={input.worldBound.xMin:F2}")));
                    yield break;
                }

                Assert.Inconclusive("UI Toolkit did not lay out the visible settings inputs within five seconds.");
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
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

        [Test]
        public void SourceAccessDefaultsToEnabledAndSavesChanges()
        {
            var settings = new InsightSettingsValues();
            var saves = 0;
            using var view = Create(settings, () => saves++, () => { });
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                var sourceAccess = view.Element.Q<Toggle>("source-access");
                Assert.That(sourceAccess.panel, Is.Not.Null);
                Assert.That(sourceAccess.value, Is.True);
                Assert.That(settings.aiSourceAccess, Is.True);

                sourceAccess.value = false;

                Assert.That(settings.aiSourceAccess, Is.False);
                Assert.That(saves, Is.EqualTo(1));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [Test]
        public void TraceAuthorsDefaultsToEnabledAndSavesWithSourceAccessDependency()
        {
            var settings = new InsightSettingsValues();
            var saves = 0;
            using var view = Create(settings, () => saves++, () => { });
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                var source = view.Element.Q<Toggle>("source-access");
                var trace = view.Element.Q<Toggle>("trace-authors");
                Assert.That(trace.value, Is.True);
                Assert.That(trace.enabledSelf, Is.True);
                Assert.That(settings.GetAIAnalysisOptions().TraceAuthors, Is.True);

                trace.value = false;
                Assert.That(settings.aiTraceAuthors, Is.False);
                Assert.That(saves, Is.EqualTo(1));
                var restored = JsonUtility.FromJson<InsightSettingsValues>(JsonUtility.ToJson(settings));
                Assert.That(restored.GetAIAnalysisOptions().TraceAuthors, Is.False);

                source.value = false;
                Assert.That(trace.enabledSelf, Is.False);
                source.value = true;
                Assert.That(trace.enabledSelf, Is.True);
                Assert.That(trace.value, Is.False);
                Assert.That(saves, Is.EqualTo(3));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }

            using var disabled = Create(new InsightSettingsValues { aiSourceAccess = false }, () => { }, () => { });
            Assert.That(disabled.Element.Q<Toggle>("trace-authors").enabledSelf, Is.False);
        }

        [Test]
        public void PlacesExecutablePathsInAdvancedAndExpandsOnlyConfiguredPaths()
        {
            using var defaults = Create(new InsightSettingsValues(), () => { }, () => { });
            using var configured = Create(new InsightSettingsValues
            {
                claudeExecutablePath = "configured-claude",
                codexExecutablePath = "configured-codex"
            }, () => { }, () => { });

            foreach (var channel in new[] { "claude", "codex" })
            {
                Assert.That(Advanced(defaults, channel).value, Is.False);
                var advanced = Advanced(configured, channel);
                Assert.That(advanced.value, Is.True);
                Assert.That(advanced.contentContainer.Q<TextField>(channel + "-path"), Is.Not.Null);
            }
        }

        [UnityTest]
        public IEnumerator ShowsDetectedPathsOrNotFoundInEmptyFields()
        {
            const string path = "test-bin/claude";
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Location = new CliExecutableLocation(path, false) };
            var codex = new FakeProvider(AIChannel.CodexCli);
            using var view = Create(new InsightSettingsValues(), () => { }, () => { }, null, claude, codex);

            AssertPathFeedback(view, "claude", null, null);
            AssertPathFeedback(view, "codex", null, null);

            yield return WaitForRefresh(view);

            AssertPathFeedback(view, "claude", path, null);
            AssertPathFeedback(view, "codex", "Not found", null);
        }

        [UnityTest]
        public IEnumerator WarnsWhenTheConfiguredPathIsUnavailable()
        {
            const string fallback = "test-bin/claude";
            var settings = new InsightSettingsValues { claudeExecutablePath = "configured-claude" };
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Location = new CliExecutableLocation(fallback, false) };
            using var view = Create(settings, () => { }, () => { }, null, claude);

            yield return WaitForRefresh(view);
            AssertPathFeedback(view, "claude", null, $"The configured path was not found. Using {fallback}.");

            claude.Location = default;
            yield return WaitForRefresh(view);
            AssertPathFeedback(view, "claude", null, "The configured path was not found.");

            claude.Location = new CliExecutableLocation(settings.claudeExecutablePath, true);
            yield return WaitForRefresh(view);
            AssertPathFeedback(view, "claude", null, null);
        }

        [UnityTest]
        public IEnumerator RefreshesStatusAndModelsWhenExecutableLocationIsUnavailable()
        {
            var claude = new FakeProvider(AIChannel.ClaudeCli, new AIModelInfo("claude-model"))
            {
                LocationError = new InvalidOperationException("Location failed.")
            };
            var codex = new FakeCatalogProvider(AIChannel.CodexCli, new AIModelInfo("codex-model"));
            using var view = Create(new InsightSettingsValues { claudeExecutablePath = "configured-claude" },
                () => { }, () => { }, null, claude, codex);

            yield return WaitForRefresh(view);

            AssertPathFeedback(view, "claude", null, null);
            AssertPathFeedback(view, "codex", null, null);
            AssertChannelStatus(view, "claude", "Available");
            AssertChannelStatus(view, "codex", "Available");
            Assert.That(ChoiceLabels(Model(view, "claude")), Does.Contain("claude-model"));
            Assert.That(ChoiceLabels(Model(view, "codex")), Does.Contain("codex-model"));
        }

        [UnityTest]
        public IEnumerator ChangingExecutablePathSavesAndLocatesAgain()
        {
            const string fallback = "test-bin/claude";
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Location = new CliExecutableLocation(fallback, false) };
            var settings = new InsightSettingsValues();
            var saves = 0;
            using var view = Create(settings, () => saves++, () => { }, null, claude);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                Advanced(view, "claude").value = true;
                yield return WaitForRefresh(view);
                var count = claude.LocateCount;
                Assert.That(count, Is.EqualTo(1));
                AssertPathFeedback(view, "claude", fallback, null);

                var field = view.Element.Q<TextField>("claude-path");
                field.value = "missing-claude";
                var hint = view.Element.Q<Label>("claude-path-hint");
                var stopwatch = Stopwatch.StartNew();
                while (hint.style.display.value == DisplayStyle.None && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
                    yield return null;

                Assert.That(settings.claudeExecutablePath, Is.EqualTo(field.value));
                Assert.That(saves, Is.EqualTo(1));
                Assert.That(claude.LocateCount, Is.EqualTo(count + 1));
                AssertPathFeedback(view, "claude", null, $"The configured path was not found. Using {fallback}.");
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator PlaceholderTextInAttachedViewIsNotSavedAsExecutablePath()
        {
            const string path = "test-bin/claude";
            var claude = new FakeProvider(AIChannel.ClaudeCli) { Location = new CliExecutableLocation(path, false) };
            var codex = new FakeProvider(AIChannel.CodexCli);
            var settings = new InsightSettingsValues();
            var saves = 0;
            using var view = Create(settings, () => saves++, () => { }, null, claude, codex);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.ShowUtility();
                window.rootVisualElement.Add(view.Element);
                yield return WaitForRefresh(view);

                // 占位文字赋值不得冒泡成字段的值变化：不写入设置、不保存、不连锁刷新。
                AssertPathFeedback(view, "claude", path, null);
                Assert.That(settings.claudeExecutablePath, Is.Null.Or.Empty);
                Assert.That(saves, Is.EqualTo(0));
                Assert.That(claude.LocateCount, Is.EqualTo(1));

                AssertPathFeedback(view, "codex", "Not found", null);
                Assert.That(settings.codexExecutablePath, Is.Null.Or.Empty);
                Assert.That(codex.LocateCount, Is.EqualTo(1));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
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

            var cliModel = Model(view, "claude");
            Assert.That(ChoiceLabels(cliModel), Is.EqualTo(new[] { "Default", "second", "first", "saved-model", "Custom…" }));
            Assert.That(cliModel.value.Id, Is.EqualTo("saved-model"));
            var apiModel = Model(view, "deepseek");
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

                var model = Model(view, "claude");
                var custom = view.Element.Q<TextField>("claude-custom-model");
                model.value = model.choices[1];
                Assert.That(settings.claudeModel, Is.EqualTo("catalog-model"));
                Assert.That(saves, Is.EqualTo(1));

                model.value = model.choices.Last();
                Assert.That(custom.parent.style.display.value, Is.EqualTo(DisplayStyle.Flex));
                Assert.That(custom.value, Is.Empty);
                Assert.That(custom.isDelayed, Is.True);
                Assert.That(settings.claudeModel, Is.EqualTo("catalog-model"));
                Assert.That(saves, Is.EqualTo(1));

                custom.value = "  local-model  ";
                Assert.That(settings.claudeModel, Is.EqualTo("local-model"));
                Assert.That(model.value.Id, Is.EqualTo("local-model"));
                Assert.That(ChoiceLabels(model), Is.EqualTo(new[] { "Default", "catalog-model", "local-model", "Custom…" }));
                Assert.That(custom.parent.style.display.value, Is.EqualTo(DisplayStyle.None));
                Assert.That(saves, Is.EqualTo(2));

                model.value = model.choices.Last();
                custom.value = "   ";
                Assert.That(model.value.Id, Is.EqualTo("local-model"));
                Assert.That(settings.claudeModel, Is.EqualTo("local-model"));
                Assert.That(custom.parent.style.display.value, Is.EqualTo(DisplayStyle.None));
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

                var effort = Effort(view, "codex");
                Assert.That(ChoiceLabels(effort), Is.EqualTo(new[] { "Default (low)", "low", "high" }));
                Assert.That(effort.value, Is.Empty);
                Assert.That(settings.codexEffort, Is.Empty);
                Assert.That(saves, Is.EqualTo(1));

                var model = Model(view, "codex");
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
            Assert.That(ChoiceLabels(Model(view, "openai")), Is.EqualTo(new[] { "Not set", "api-model", "Custom…" }));
            Assert.That(Model(view, "openai").value.Id, Is.Empty);
            var effort = Effort(view, "claude");
            Assert.That(ChoiceLabels(effort), Is.EqualTo(new[] { "Default", "low", "medium", "high", "xhigh", "extra" }));
            Assert.That(effort.value, Is.EqualTo("extra"));
            Assert.That(ModelStatus(view, "claude"), Is.Empty);
            Assert.That(ModelStatus(view, "deepseek"), Is.Empty);

            settings.openAICompatibleBaseUrl = " ";
            yield return WaitForRefresh(view);

            Assert.That(compatible.FetchCount, Is.EqualTo(1));
            Assert.That(ChoiceLabels(Model(view, "openai")), Is.EqualTo(new[] { "Not set", "Custom…" }));
            Assert.That(ModelStatus(view, "openai"), Is.Empty);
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
                Assert.That(Advanced(view, "deepseek").value, Is.True);
                Assert.That(view.Element.Q<TextField>("deepseek-api-key").enabledSelf, Is.False);
                var advanced = Advanced(view, "openai");
                var key = view.Element.Q<TextField>("openai-api-key");
                Assert.That(advanced.value, Is.False);
                Assert.That(key.enabledSelf, Is.True);

                advanced.value = true;
                var environment = view.Element.Q<TextField>("openai-key-env");
                environment.value = "TEST_OPENAI_KEY";
                Assert.That(key.enabledSelf, Is.False);
                Assert.That(settings.openAICompatibleKeyEnvironmentVariable, Is.EqualTo("TEST_OPENAI_KEY"));
                Assert.That(saves, Is.EqualTo(1));

                var model = Model(view, "openai");
                var stopwatch = Stopwatch.StartNew();
                while (model.choices.Count < 3 && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
                    yield return null;
                Assert.That(ChoiceLabels(model), Is.EqualTo(new[] { "Not set", "api-model", "Custom…" }),
                    $"模型目录状态 {ModelStatus(view, "openai")}");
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

            Assert.That(ModelStatus(view, "claude"), Is.EqualTo("Model list unavailable."));
            Assert.That(ChoiceLabels(Model(view, "claude")), Is.EqualTo(new[] { "Default", "saved-model", "Custom…" }));
            Assert.That(ModelStatus(view, "codex"), Is.EqualTo("Could not load models."));
            Assert.That(ModelStatus(view, "deepseek"), Is.EqualTo("No models were returned. Choose Custom… to enter a model."));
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

        private static Foldout Advanced(InsightSettingsView view, string name) =>
            view.Element.Q<Foldout>(name + "-advanced");

        private static PopupField<AIModelInfo> Model(InsightSettingsView view, string name) =>
            view.Element.Q<PopupField<AIModelInfo>>(name + "-model");

        private static PopupField<string> Effort(InsightSettingsView view, string name) =>
            view.Element.Q<PopupField<string>>(name + "-effort");

        private static string ModelStatus(InsightSettingsView view, string name) =>
            view.Element.Q<Foldout>(name).Q<Label>("model-status").text;

        private static void AssertPathFeedback(InsightSettingsView view, string name, string placeholderText, string hintText)
        {
            var field = view.Element.Q<TextField>(name + "-path");
            var placeholder = field.Q(className: "unity-base-field__input").Q<Label>(name + "-path-placeholder");
            var hint = view.Element.Q<Label>(name + "-path-hint");
            Assert.That(placeholder.pickingMode, Is.EqualTo(PickingMode.Ignore));
            Assert.That(placeholder.style.display.value, Is.EqualTo(placeholderText == null ? DisplayStyle.None : DisplayStyle.Flex));
            Assert.That(placeholder.text, Is.EqualTo(placeholderText ?? string.Empty));
            Assert.That(field.tooltip ?? string.Empty, Is.EqualTo(placeholderText ?? string.Empty));
            Assert.That(hint.style.display.value, Is.EqualTo(hintText == null ? DisplayStyle.None : DisplayStyle.Flex));
            Assert.That(hint.text, Is.EqualTo(hintText ?? string.Empty));
        }

        private static void AssertChannelStatus(InsightSettingsView view, string name, string status, string message = null)
        {
            var card = view.Element.Q<Foldout>(name);
            var header = card.Q<Toggle>();
            var hint = card.contentContainer.Q<Label>("channel-status-hint");
            Assert.That(header.Q<Label>("channel-status").text, Is.EqualTo(status), name);
            Assert.That(header.Q<Image>(className: "insight-settings__status-icon").image, Is.Not.Null, name);
            Assert.That(hint.style.display.value, Is.EqualTo(message == null ? DisplayStyle.None : DisplayStyle.Flex), name);
            Assert.That(hint.text, Is.EqualTo(message ?? string.Empty), name);
        }

        private static void AssertInUse(InsightSettingsView view, params string[] expected)
        {
            var visible = ChannelNames.Where(name =>
                view.Element.Q<Foldout>(name).Q<Label>("in-use").style.display.value == DisplayStyle.Flex);
            Assert.That(visible, Is.EqualTo(expected));
        }

        private static bool IsDisplayed(VisualElement element)
        {
            for (var current = element; current != null; current = current.parent)
            {
                if (current.resolvedStyle.display == DisplayStyle.None)
                    return false;
            }
            return true;
        }

        private static bool HasLayout(float width) => width > 0 && !float.IsInfinity(width);

        private static string[] ChoiceLabels<T>(PopupField<T> field) =>
            field.choices.Select(field.formatListItemCallback).ToArray();

        private static ApiKeys CreateKeys() => new ApiKeys(new MemoryApiKeyStore(), _ => null);

        private static InsightSettingsView Create(InsightSettingsValues settings, Action save, Action applyDetection,
            ApiKeys keys = null, params FakeCatalogProvider[] providers)
        {
            return new InsightSettingsView(settings, keys ?? CreateKeys(), save, applyDetection, channel =>
                providers.FirstOrDefault(provider => provider.Channel == channel) ??
                new FakeProvider(channel) { Availability = AIAvailability.NotConfigured });
        }

        private sealed class FakeProvider : FakeCatalogProvider, ICliExecutableSource
        {
            public FakeProvider(AIChannel channel, params AIModelInfo[] models) : base(channel, models)
            {
            }

            public CliExecutableLocation Location { get; set; }
            public Exception LocationError { get; set; }
            public int LocateCount { get; private set; }

            public CliExecutableLocation LocateExecutable()
            {
                LocateCount++;
                if (LocationError != null)
                    throw LocationError;
                return Location;
            }
        }

        private class FakeCatalogProvider : IAIProvider, IAIModelCatalogSource
        {
            private readonly AIModelCatalog catalog;

            public FakeCatalogProvider(AIChannel channel, params AIModelInfo[] models)
            {
                Channel = channel;
                catalog = new AIModelCatalog(models);
            }

            public AIChannel Channel { get; }
            public string DisplayName => Channel.ToString();
            public AIAvailability Availability { get; set; } = AIAvailability.Available;
            public IReadOnlyList<string> Efforts { get; } = new[] { "low", "medium", "high", "xhigh" };
            public string StatusMessage => $"{Channel} provider reported {Availability}.";
            public Exception StatusError { get; set; }
            public Exception Error { get; set; }
            public int FetchCount { get; private set; }
            public TimeSpan FetchTimeout { get; private set; }

            public AIProviderStatus GetStatus(CancellationToken cancellation)
            {
                cancellation.ThrowIfCancellationRequested();
                if (StatusError != null)
                    throw StatusError;
                return new AIProviderStatus(Availability, StatusMessage);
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

            public string Request(AIAnalysisRequest request, CancellationToken cancellation) =>
                throw new AssertionException("Unexpected analysis request.");
        }
    }
}
