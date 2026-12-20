using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tsui.ProfilerInsight.AI;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal sealed class AnalysisChoiceView : IDisposable
    {
        private const string StyleSheetPath = "Packages/com.tsui.profiler-insight/Editor/UI/Styles/InsightPreferences.uss";
        private const string Checking = "Checking…";
        private const string Unavailable = "The selected AI channel is unavailable.";
        private static readonly TimeSpan ModelTimeout = TimeSpan.FromSeconds(30);
        private static readonly string[] ChannelNames =
            { "Auto", "Claude Code CLI", "Codex CLI", "DeepSeek API", "OpenAI Compatible API" };

        private readonly AIAnalysisOptions options;
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly CancellationToken token;
        private readonly Dictionary<AIChannel, ChannelState> states;
        private readonly DropdownField channel;
        private readonly DropdownField model = new DropdownField { name = "choice-model" };
        private readonly DropdownField effort = new DropdownField { name = "choice-effort" };
        private readonly Label hint = new Label { name = "choice-hint" };
        private readonly Button analyzeButton;
        private readonly Task statusQueries;

        private ChannelState effective;
        private string defaultEffortLabel = "Default";
        private bool disposed;

        public AnalysisChoiceView(IAIChoiceSource source, Action<AIAnalysisChoice> analyze)
        {
            options = source.ReadOptions();
            token = cancellation.Token;
            // Provider 工厂需要在编辑器主线程读取配置。
            states = AIAnalysisService.AutoOrder.ToDictionary(
                id => id, id => new ChannelState(id, source.CreateProvider(id)));

            Element = new VisualElement();
            Element.AddToClassList("insight-analysis-choice");
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (styleSheet != null)
                Element.styleSheets.Add(styleSheet);

            channel = new DropdownField(ChannelNames.ToList(), (int)options.Channel) { name = "choice-channel" };
            model.formatSelectedValueCallback = model.formatListItemCallback = FormatModel;
            effort.formatSelectedValueCallback = effort.formatListItemCallback =
                value => string.IsNullOrEmpty(value) ? defaultEffortLabel : value;
            analyzeButton = new Button(() =>
            {
                if (!disposed && analyzeButton.enabledSelf)
                    analyze(effective == null
                        ? new AIAnalysisChoice(AIChannel.Auto, null, null)
                        : new AIAnalysisChoice(effective.Channel, model.value, effort.value));
            }) { name = "choice-analyze", text = "Analyze" };

            analyzeButton.AddToClassList("insight-analysis-choice__analyze");
            AddField("Channel", channel);
            AddField("Model", model);
            AddField("Reasoning Effort", effort);
            hint.AddToClassList("insight-settings__hint");
            Element.Add(hint);
            Element.Add(analyzeButton);

            channel.RegisterValueChangedCallback(change =>
            {
                if (!disposed && change.target == channel)
                    UpdateSelection(reset: true);
            });
            model.RegisterValueChangedCallback(change =>
            {
                if (!disposed && change.target == model)
                    RebuildEfforts(effort.value);
            });

            UpdateSelection(reset: true);
            statusQueries = Task.WhenAll(states.Values.Select(QueryStatus));
        }

        public VisualElement Element { get; }

        internal async Task WaitForQueries()
        {
            await statusQueries;
            if (effective?.ModelQuery != null)
                await effective.ModelQuery;
        }

        public void Dispose()
        {
            if (disposed)
                return;

            disposed = true;
            cancellation.Cancel();
            _ = FinishQueries();
        }

        private async Task FinishQueries()
        {
            try
            {
                await statusQueries;
                await Task.WhenAll(states.Values.Select(state => state.ModelQuery ?? Task.CompletedTask));
            }
            finally
            {
                cancellation.Dispose();
            }
        }

        private AIChannel SelectedChannel => (AIChannel)channel.index;

        private async Task QueryStatus(ChannelState state)
        {
            AIProviderStatus status;
            try
            {
                status = state.Provider == null
                    ? new AIProviderStatus(AIAvailability.NotConfigured, Unavailable)
                    : await Task.Run(() => state.Provider.GetStatus(token), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                status = new AIProviderStatus(AIAvailability.NotConfigured,
                    error is AIProviderException ? error.Message : Unavailable);
            }

            if (disposed)
                return;

            state.Status = status;
            UpdateSelection();
        }

        private ChannelState ResolveAuto(out bool checking)
        {
            foreach (var id in AIAnalysisService.AutoOrder)
            {
                var state = states[id];
                if (!state.Status.HasValue)
                {
                    checking = true;
                    return null;
                }

                if (state.IsAvailable)
                {
                    checking = false;
                    return state;
                }
            }

            checking = false;
            return null;
        }

        private void UpdateSelection(bool reset = false)
        {
            var selected = SelectedChannel;
            var checking = false;
            var next = selected == AIChannel.Auto ? ResolveAuto(out checking) : states[selected];
            checking |= next != null && !next.Status.HasValue;
            if (reset || effective != next)
            {
                effective = next;
                RebuildModels(ConfiguredModel, effective == null ? null : options.EffortFor(effective.Channel));
            }

            model.SetEnabled(effective != null);
            effort.SetEnabled(effective != null);
            analyzeButton.SetEnabled(checking || effective?.IsAvailable == true);

            if (effective?.IsAvailable == true && effective.CatalogSource != null && effective.ModelQuery == null)
            {
                effective.ModelMessage = "Loading models…";
                effective.ModelQuery = QueryModels(effective);
            }

            UpdateHint(checking);
        }

        private void UpdateHint(bool checking)
        {
            string message;
            if (checking)
                message = Checking;
            else if (effective == null)
                message = "No AI channel is available. Configure one in Preferences.";
            else if (!effective.IsAvailable)
                message = effective.Status?.Message;
            else
                message = SelectedChannel == AIChannel.Auto ? $"Auto will use {effective.Provider.DisplayName}." : null;

            var modelMessage = effective?.ModelMessage;
            if (!string.IsNullOrEmpty(modelMessage))
                message = string.IsNullOrEmpty(message) ? modelMessage : $"{message}\n{modelMessage}";

            hint.text = message ?? string.Empty;
            hint.tooltip = hint.text;
            InsightViewLayout.SetVisible(hint, !string.IsNullOrEmpty(message));
        }

        private async Task QueryModels(ChannelState state)
        {
            try
            {
                var catalog = await Task.Run(() => state.CatalogSource.FetchModels(ModelTimeout, token), token);
                if (disposed)
                    return;

                state.Catalog = catalog;
                state.ModelMessage = null;
                if (effective == state)
                    RebuildModels(model.value, effort.value);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                if (disposed)
                    return;

                state.ModelMessage = error is AIProviderException ? error.Message : "Could not load models.";
            }

            if (effective == state)
                UpdateHint(checking: false);
        }

        private string ConfiguredModel => effective == null ? string.Empty : options.ModelFor(effective.Channel) ?? string.Empty;

        private void RebuildModels(string selected, string selectedEffort)
        {
            var choices = new List<string> { ConfiguredModel };
            if (effective?.Catalog != null)
                choices.AddRange(effective.Catalog.Models.Select(item => item.Id));

            model.choices = choices.Distinct().ToList();
            model.SetValueWithoutNotify(selected);
            RebuildEfforts(selectedEffort);
        }

        private void RebuildEfforts(string selected)
        {
            var modelInfo = effective?.Catalog?.Models.FirstOrDefault(item => item.Id == model.value);
            var hasModelEfforts = modelInfo?.Efforts.Count > 0;
            var choices = new List<string> { string.Empty };
            choices.AddRange(hasModelEfforts ? modelInfo.Efforts : effective?.CatalogSource?.Efforts ?? Array.Empty<string>());

            selected ??= string.Empty;
            if (!choices.Contains(selected))
            {
                if (hasModelEfforts)
                    selected = string.Empty;
                else
                    choices.Add(selected);
            }

            defaultEffortLabel = string.IsNullOrWhiteSpace(modelInfo?.DefaultEffort)
                ? "Default" : $"Default ({modelInfo.DefaultEffort})";
            effort.choices = choices.Distinct().ToList();
            effort.SetValueWithoutNotify(selected);
        }

        private string FormatModel(string value)
        {
            if (!string.IsNullOrEmpty(value))
                return value;
            if (effective == null)
                return string.Empty;
            return effective.Channel == AIChannel.OpenAICompatible ? "Not set" : "Default";
        }

        private void AddField(string caption, VisualElement field)
        {
            var row = new VisualElement();
            row.AddToClassList("insight-settings__row");
            var label = new Label(caption);
            label.AddToClassList("insight-settings__label");
            field.AddToClassList("insight-settings__field");
            row.Add(label);
            row.Add(field);
            Element.Add(row);
        }

        private sealed class ChannelState
        {
            public ChannelState(AIChannel channel, IAIProvider provider)
            {
                Channel = channel;
                Provider = provider;
            }

            public AIChannel Channel { get; }
            public IAIProvider Provider { get; }
            public IAIModelCatalogSource CatalogSource => Provider as IAIModelCatalogSource;
            public AIProviderStatus? Status { get; set; }
            public bool IsAvailable => Status?.Availability == AIAvailability.Available;
            public AIModelCatalog Catalog { get; set; }
            public Task ModelQuery { get; set; }
            public string ModelMessage { get; set; }
        }
    }

    internal sealed class AnalysisChoicePopup : PopupWindowContent
    {
        private readonly IAIChoiceSource source;
        private readonly Action<AIAnalysisChoice> analyze;
        private AnalysisChoiceView view;

        public AnalysisChoicePopup(IAIChoiceSource source, Action<AIAnalysisChoice> analyze)
        {
            this.source = source;
            this.analyze = analyze;
        }

        public override Vector2 GetWindowSize() => new Vector2(340, 180);

        public override void OnOpen()
        {
            view = new AnalysisChoiceView(source, choice =>
            {
                editorWindow.Close();
                analyze(choice);
            });
            editorWindow.rootVisualElement.Add(view.Element);
        }

        public override void OnGUI(Rect rect)
        {
        }

        public override void OnClose() => view?.Dispose();
    }
}
