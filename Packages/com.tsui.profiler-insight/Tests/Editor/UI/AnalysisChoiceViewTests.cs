using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Tests.AI;
using Tsui.ProfilerInsight.Tests.Preview;
using Tsui.ProfilerInsight.UI.Views;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.Tests.UI
{
    internal sealed class AnalysisChoiceViewTests
    {
        [UnityTest]
        public IEnumerator ShowsConfiguredChoicesAndConfirmsTheCurrentSelection()
        {
            var options = new AIAnalysisOptions(AIChannel.ClaudeCli, claudeModel: "configured-claude",
                codexModel: "configured-codex", claudeEffort: "high", codexEffort: "low");
            var codex = new CatalogProvider(AIChannel.CodexCli, new[]
            {
                new AIModelInfo("configured-codex"),
                new AIModelInfo("alternate", "medium", new[] { "medium", "xhigh" })
            });
            var source = new ChoiceSource(options, new TestAIProvider(), codex);
            AIAnalysisChoice? choice = null;
            using var view = new AnalysisChoiceView(source, selection => choice = selection);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.Show();
                window.rootVisualElement.Add(view.Element);
                var channel = view.Element.Q<DropdownField>("choice-channel");
                var model = view.Element.Q<DropdownField>("choice-model");
                var effort = view.Element.Q<DropdownField>("choice-effort");

                Assert.That(channel.value, Is.EqualTo("Claude Code CLI"));
                Assert.That(model.value, Is.EqualTo("configured-claude"));
                Assert.That(effort.value, Is.EqualTo("high"));

                channel.value = "Codex CLI";
                Assert.That(model.value, Is.EqualTo("configured-codex"));
                Assert.That(effort.value, Is.EqualTo("low"));

                yield return WaitFor(view.WaitForQueries());
                Assert.That(model.choices, Is.EqualTo(new[] { "configured-codex", "alternate" }));
                Assert.That(effort.choices, Is.EqualTo(new[] { "", "low", "high" }));

                model.value = "alternate";
                Assert.That(effort.value, Is.Empty);
                Assert.That(effort.choices, Is.EqualTo(new[] { "", "medium", "xhigh" }));
                Assert.That(effort.formatSelectedValueCallback(effort.value), Is.EqualTo("Default (medium)"));
                effort.value = "xhigh";
                ClickAnalyze(view);

                Assert.That(choice, Is.EqualTo(new AIAnalysisChoice(AIChannel.CodexCli, "alternate", "xhigh")));
                Assert.That(source.ReadOptions().CodexModel, Is.EqualTo("configured-codex"));
                Assert.That(source.ReadOptions().CodexEffort, Is.EqualTo("low"));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator AutoFollowsPriorityAndShowsUnavailableStatusWhenSwitchingToAFixedChannel()
        {
            var claude = new TestAIProvider
            {
                Status = _ => new AIProviderStatus(AIAvailability.NotSignedIn, "Sign in to Claude.")
            };
            var source = new ChoiceSource(new AIAnalysisOptions(AIChannel.Auto, codexModel: "configured-codex"),
                new TestAIProvider(AIChannel.DeepSeek), new TestAIProvider(AIChannel.CodexCli), claude);
            AIAnalysisChoice? choice = null;
            using var view = new AnalysisChoiceView(source, selection => choice = selection);
            var window = ScriptableObject.CreateInstance<InsightTestWindow>();
            try
            {
                window.Show();
                window.rootVisualElement.Add(view.Element);
                yield return WaitFor(view.WaitForQueries());

                var channel = view.Element.Q<DropdownField>("choice-channel");
                var model = view.Element.Q<DropdownField>("choice-model");
                var hint = view.Element.Q<Label>("choice-hint");
                var analyze = view.Element.Q<Button>("choice-analyze");
                Assert.That(channel.value, Is.EqualTo("Auto"));
                Assert.That(model.value, Is.EqualTo("configured-codex"));
                Assert.That(hint.text, Is.EqualTo("Auto will use CodexCli."));
                Assert.That(analyze.enabledSelf, Is.True);
                ClickAnalyze(view);
                Assert.That(choice, Is.EqualTo(new AIAnalysisChoice(AIChannel.CodexCli, "configured-codex", "")));

                channel.value = "Claude Code CLI";
                Assert.That(analyze.enabledSelf, Is.False);
                Assert.That(hint.text, Is.EqualTo("Sign in to Claude."));
            }
            finally
            {
                InsightTestWindow.CloseAndForget(window);
            }
        }

        [UnityTest]
        public IEnumerator AutoWithoutAnAvailableChannelCannotBeConfirmed()
        {
            using var view = new AnalysisChoiceView(new ChoiceSource(new AIAnalysisOptions(AIChannel.Auto)),
                _ => Assert.Fail("An unavailable channel cannot be confirmed."));
            yield return WaitFor(view.WaitForQueries());

            Assert.That(view.Element.Q<Button>("choice-analyze").enabledSelf, Is.False);
            Assert.That(view.Element.Q<Label>("choice-hint").text,
                Is.EqualTo("No AI channel is available. Configure one in Preferences."));
            ClickAnalyze(view);
        }

        [UnityTest]
        public IEnumerator DisposingWhileCheckingKeepsTheViewAndCancelsTheQuery()
        {
            var statusEntered = new TaskCompletionSource<bool>();
            var releaseStatus = new TaskCompletionSource<bool>();
            var canceled = false;
            var claude = new TestAIProvider
            {
                Status = token =>
                {
                    statusEntered.SetResult(true);
                    if (!releaseStatus.Task.Wait(TimeSpan.FromSeconds(5)))
                        throw new TimeoutException();
                    canceled = token.IsCancellationRequested;
                    return new AIProviderStatus(AIAvailability.Available, "Done");
                }
            };
            AIAnalysisChoice? choice = null;
            using var view = new AnalysisChoiceView(new ChoiceSource(new AIAnalysisOptions(AIChannel.Auto), claude),
                selection => choice = selection);
            try
            {
                yield return WaitFor(statusEntered.Task);
                Assert.That(view.Element.Q<Label>("choice-hint").text, Is.EqualTo("Checking…"));
                Assert.That(view.Element.Q<Button>("choice-analyze").enabledSelf, Is.True);
                ClickAnalyze(view);
                Assert.That(choice, Is.EqualTo(new AIAnalysisChoice(AIChannel.Auto, null, null)));
                view.Dispose();
            }
            finally
            {
                releaseStatus.TrySetResult(true);
            }

            yield return WaitFor(view.WaitForQueries());
            Assert.That(canceled, Is.True);
            Assert.That(view.Element.Q<Label>("choice-hint").text, Is.EqualTo("Checking…"));
            Assert.That(view.Element.Q<DropdownField>("choice-model").value, Is.Empty);
        }

        private static IEnumerator WaitFor(Task query)
        {
            var stopwatch = Stopwatch.StartNew();
            while (!query.IsCompleted && stopwatch.Elapsed < TimeSpan.FromSeconds(5))
                yield return null;
            Assert.That(query.IsCompleted, Is.True, "查询超时。");
            query.GetAwaiter().GetResult();
        }

        private static void ClickAnalyze(AnalysisChoiceView view)
        {
            var invoke = typeof(Clickable).GetMethod("Invoke", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(invoke, Is.Not.Null);
            invoke.Invoke(view.Element.Q<Button>("choice-analyze").clickable, new object[] { null });
        }

        private sealed class ChoiceSource : IAIChoiceSource
        {
            private readonly AIAnalysisOptions options;
            private readonly IAIProvider[] providers;

            public ChoiceSource(AIAnalysisOptions options, params IAIProvider[] providers)
            {
                this.options = options;
                this.providers = providers;
            }

            public AIAnalysisOptions ReadOptions() => options;

            public IAIProvider CreateProvider(AIChannel channel) => providers.FirstOrDefault(provider => provider.Channel == channel);
        }

        private sealed class CatalogProvider : IAIProvider, IAIModelCatalogSource
        {
            private readonly AIModelCatalog catalog;

            public CatalogProvider(AIChannel channel, IEnumerable<AIModelInfo> models)
            {
                Channel = channel;
                catalog = new AIModelCatalog(models);
            }

            public AIChannel Channel { get; }
            public string DisplayName => Channel.ToString();
            public IReadOnlyList<string> Efforts { get; } = new[] { "low", "high" };

            public AIProviderStatus GetStatus(CancellationToken cancellation) =>
                new AIProviderStatus(AIAvailability.Available, "Ready");

            public AIModelCatalog FetchModels(TimeSpan timeout, CancellationToken cancellation) => catalog;

            public string Request(AIAnalysisRequest request, CancellationToken cancellation) => throw new NotSupportedException();
        }
    }
}
