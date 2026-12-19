using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Settings;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine.UIElements;

namespace Tsui.ProfilerInsight.UI.Views
{
    internal static class InsightPreferences
    {
        internal const string Path = "Preferences/Profiler Insight";

        public static void Open() => SettingsService.OpenUserPreferences(Path);

        [SettingsProvider]
        public static SettingsProvider CreateProvider()
        {
            InsightSettingsView view = null;
            return new SettingsProvider(Path, SettingsScope.User)
            {
                activateHandler = (_, root) =>
                {
                    var settings = InsightSettings.instance;
                    var keys = new ApiKeys(new EditorPrefsApiKeyStore());
                    var factory = new AIProviderFactory(keys);
                    view = new InsightSettingsView(settings.Values, keys, settings.SaveChanges,
                        InsightSession.ApplyCurrentDetectionSettings, channel => factory.CreateProvider(channel, settings.Values));
                    root.Add(view.Element);
                    view.RefreshStatuses();
                },
                deactivateHandler = () =>
                {
                    view?.Dispose();
                    view = null;
                }
            };
        }
    }

    internal sealed class InsightSettingsView : IDisposable
    {
        private readonly InsightSettingsValues settings;
        private readonly ApiKeys keys;
        private readonly Action save;
        private readonly Action applyDetection;
        private readonly Func<AIChannel, IAIProvider> createProvider;
        private readonly List<ChannelControls> channels = new List<ChannelControls>();
        private bool disposed;

        public InsightSettingsView(InsightSettingsValues settings, ApiKeys keys, Action save, Action applyDetection,
            Func<AIChannel, IAIProvider> createProvider)
        {
            this.settings = settings;
            this.keys = keys;
            this.save = save;
            this.applyDetection = applyDetection;
            this.createProvider = createProvider;
            Element = new ScrollView();
            Element.style.flexGrow = 1;
            Element.RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
            BuildDetection(AddSection(Element, "Detection"));
            BuildStorage(AddSection(Element, "Storage"));
            BuildAI(AddSection(Element, "AI"));
        }

        public VisualElement Element { get; }

        private void BuildDetection(VisualElement section)
        {
            var monitoring = new Toggle("Enable Monitoring") { value = settings.monitoringEnabled };
            monitoring.RegisterValueChangedCallback(change => Change(() => settings.monitoringEnabled = change.newValue, applyDetection));
            section.Add(monitoring);
            // 工具栏也可修改监控开关。
            monitoring.schedule.Execute(() => monitoring.SetValueWithoutNotify(settings.monitoringEnabled)).Every(250);

            var mode = new EnumField("Mode", settings.mode);
            mode.RegisterValueChangedCallback(change => Change(() => settings.mode = (DetectionMode)change.newValue, applyDetection));
            section.Add(mode);
            AddNumber(section, new FloatField("Fixed Threshold (ms)") { name = "fixed-threshold" }, settings.fixedThresholdMs,
                value => value > 0 && !float.IsInfinity(value), "Enter a finite value greater than zero.",
                value => settings.fixedThresholdMs = value, applyDetection);
            AddNumber(section, new FloatField("Dynamic Multiplier"), settings.dynamicMultiplier,
                value => value > 0 && !float.IsInfinity(value), "Enter a finite value greater than zero.",
                value => settings.dynamicMultiplier = value, applyDetection);
            AddNumber(section, new IntegerField("Target Frame Rate"), settings.targetFrameRate,
                value => value > 0, "Enter a frame rate greater than zero.", value => settings.targetFrameRate = value, applyDetection);
            AddNumber(section, new IntegerField("Baseline Window"), settings.baselineWindow,
                value => value >= Math.Max(1, settings.minBaselineFrames) && value <= 100000,
                "Enter a window between the minimum baseline frame count and 100,000.",
                value => settings.baselineWindow = value, applyDetection);
            AddNumber(section, new IntegerField("Minimum Baseline Frames"), settings.minBaselineFrames,
                value => value > 0 && value <= settings.baselineWindow, "Enter a frame count between 1 and the baseline window.",
                value => settings.minBaselineFrames = value, applyDetection);
            AddNumber(section, new IntegerField("Maximum Segment Frames"), settings.maxSegmentFrames,
                value => value > 0, "Enter a frame count greater than zero.", value => settings.maxSegmentFrames = value, applyDetection);
        }

        private void BuildStorage(VisualElement section)
        {
            section.Add(new HelpBox("Storage changes take effect after the next script reload or editor restart.", HelpBoxMessageType.Info));
            AddText(section, "Data Directory", settings.dataDirectory, value => settings.dataDirectory = value);
            AddNumber(section, new IntegerField("Maximum Records per Session"), settings.maxRecords,
                value => value >= 0, "Enter zero or a positive record limit.", value => settings.maxRecords = value);
            AddNumber(section, new IntegerField("Maximum Sessions"), settings.maxSessions,
                value => value > 0, "Enter a session limit greater than zero.", value => settings.maxSessions = value);
        }

        private void BuildAI(VisualElement section)
        {
            AddChoice(section, "Default Channel",
                new[] { "Auto", "Claude Code CLI", "Codex CLI", "DeepSeek API", "OpenAI Compatible API" },
                (int)settings.defaultAIChannel, index => settings.defaultAIChannel = (AIChannel)index);
            AddNumber(section, new IntegerField("Request Timeout (seconds)"), settings.aiRequestTimeoutSeconds,
                value => value > 0 && value <= int.MaxValue / 1000, "Enter a timeout between 1 and 2,147,483 seconds.",
                value => settings.aiRequestTimeoutSeconds = value);
            AddChoice(section, "Report Language", new[] { "English", "Simplified Chinese" },
                (int)settings.reportLanguage, index => settings.reportLanguage = (AIReportLanguage)index);

            section.Add(new Button(RefreshStatuses) { text = "Refresh" });
            BuildCli(section, AIChannel.ClaudeCli, "Claude Code CLI", settings.claudeExecutablePath, settings.claudeModel,
                value => settings.claudeExecutablePath = value, value => settings.claudeModel = value);
            BuildCli(section, AIChannel.CodexCli, "Codex CLI", settings.codexExecutablePath, settings.codexModel,
                value => settings.codexExecutablePath = value, value => settings.codexModel = value);
            BuildHttp(section, AIChannel.DeepSeek, "DeepSeek API");
            BuildHttp(section, AIChannel.OpenAICompatible, "OpenAI Compatible API");
        }

        private void BuildCli(VisualElement parent, AIChannel channel, string title, string path, string model,
            Action<string> setPath, Action<string> setModel)
        {
            var section = AddSection(parent, title);
            var controls = AddChannel(section, channel);
            AddText(section, "Executable Path", path, setPath, () => _ = RefreshStatus(controls));
            AddText(section, "Model", model, setModel);
        }

        private void BuildHttp(VisualElement parent, AIChannel channel, string title)
        {
            var section = AddSection(parent, title);
            var controls = AddChannel(section, channel);
            var deepSeek = channel == AIChannel.DeepSeek;
            var environmentVariable = deepSeek ? settings.deepSeekKeyEnvironmentVariable : settings.openAICompatibleKeyEnvironmentVariable;

            var keyRow = AddRow(section);
            var keyField = new TextField("API Key") { isPasswordField = true, isDelayed = true };
            keyField.SetValueWithoutNotify(keys.ReadStored(channel) ?? string.Empty);
            keyField.SetEnabled(string.IsNullOrWhiteSpace(environmentVariable));
            keyField.style.flexGrow = 1;
            keyRow.Add(keyField);
            keyField.RegisterValueChangedCallback(change =>
            {
                keys.Save(channel, change.newValue);
                RefreshHttpConfiguration(controls);
            });
            keyRow.Add(new Button(() =>
            {
                keys.Clear(channel);
                keyField.SetValueWithoutNotify(string.Empty);
                RefreshHttpConfiguration(controls);
            }) { text = "Clear" });

            var environment = AddText(section, "API Key Environment Variable", environmentVariable, value =>
            {
                if (deepSeek)
                    settings.deepSeekKeyEnvironmentVariable = value;
                else
                    settings.openAICompatibleKeyEnvironmentVariable = value;
                keyField.SetEnabled(string.IsNullOrWhiteSpace(value));
            }, () => RefreshHttpConfiguration(controls));
            environment.tooltip = "When set, the API key is read from this environment variable.";

            if (!deepSeek)
                AddText(section, "Base URL", settings.openAICompatibleBaseUrl,
                    value => settings.openAICompatibleBaseUrl = value, () => RefreshHttpConfiguration(controls));

            var modelRow = AddRow(section);
            var model = AddText(modelRow, "Model", deepSeek ? settings.DeepSeekModel : settings.openAICompatibleModel, value =>
            {
                if (deepSeek)
                    settings.deepSeekModel = value;
                else
                    settings.openAICompatibleModel = value;
            }, () => _ = RefreshStatus(controls));
            if (deepSeek)
                model.tooltip = "Leave blank to use " + OpenAICompatibleProvider.DefaultDeepSeekModel + ".";
            model.style.flexGrow = 1;
            controls.Fetch = new Button(() => _ = FetchModels(controls, model)) { text = "Fetch Models" };
            modelRow.Add(controls.Fetch);

            controls.ModelMenu = new ToolbarMenu { text = "Choose Model" };
            controls.ModelMenu.style.display = DisplayStyle.None;
            section.Add(controls.ModelMenu);
            controls.ModelStatus = AddStatusLabel(section);
        }

        public void RefreshStatuses()
        {
            foreach (var channel in channels)
                _ = RefreshStatus(channel);
        }

        private async Task RefreshStatus(ChannelControls controls)
        {
            if (disposed)
                return;
            controls.StatusQuery?.Cancel();
            var query = new CancellationTokenSource();
            controls.StatusQuery = query;
            controls.Status.text = "Checking status…";
            try
            {
                var provider = createProvider(controls.Channel);
                var status = await Task.Run(() => provider.GetStatus(query.Token), query.Token);
                if (!query.IsCancellationRequested)
                    controls.Status.text = status.Message;
            }
            catch (OperationCanceledException) when (query.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (!query.IsCancellationRequested)
                    controls.Status.text = error is AIProviderException ? error.Message : "Could not check the channel status.";
            }
            finally
            {
                if (controls.StatusQuery == query)
                    controls.StatusQuery = null;
                query.Dispose();
            }
        }

        private async Task FetchModels(ChannelControls controls, TextField model)
        {
            if (disposed)
                return;
            ResetModels(controls);
            var query = new CancellationTokenSource();
            controls.ModelQuery = query;
            controls.ModelStatus.text = "Fetching models…";
            controls.Fetch.SetEnabled(false);
            try
            {
                var provider = (OpenAICompatibleProvider)createProvider(controls.Channel);
                var timeout = settings.GetAIAnalysisOptions().Timeout;
                var models = await Task.Run(() => provider.FetchModels(timeout, query.Token), query.Token);
                if (query.IsCancellationRequested)
                    return;
                foreach (var id in models)
                    controls.ModelMenu.menu.AppendAction(id, _ => model.value = id);
                controls.ModelMenu.style.display = models.Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                controls.ModelStatus.text = models.Count == 0 ? "No models were returned. Enter a model manually." : string.Empty;
            }
            catch (OperationCanceledException) when (query.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (!query.IsCancellationRequested)
                    controls.ModelStatus.text = error is AIProviderException ? error.Message : "Could not fetch models.";
            }
            finally
            {
                if (controls.ModelQuery == query)
                {
                    controls.ModelQuery = null;
                    if (!disposed)
                        controls.Fetch.SetEnabled(true);
                }
                query.Dispose();
            }
        }

        private void RefreshHttpConfiguration(ChannelControls controls)
        {
            ResetModels(controls);
            _ = RefreshStatus(controls);
        }

        private static void ResetModels(ChannelControls controls)
        {
            controls.ModelQuery?.Cancel();
            controls.ModelQuery = null;
            controls.Fetch.SetEnabled(true);
            controls.ModelStatus.text = string.Empty;
            controls.ModelMenu.menu.MenuItems().Clear();
            controls.ModelMenu.style.display = DisplayStyle.None;
        }

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;
            foreach (var channel in channels)
            {
                channel.StatusQuery?.Cancel();
                channel.ModelQuery?.Cancel();
            }
        }

        private ChannelControls AddChannel(VisualElement section, AIChannel channel)
        {
            var controls = new ChannelControls { Channel = channel, Status = AddStatusLabel(section) };
            channels.Add(controls);
            return controls;
        }

        private static Foldout AddSection(VisualElement parent, string label)
        {
            var section = new Foldout { text = label, value = true };
            section.style.marginBottom = 4;
            parent.Add(section);
            return section;
        }

        private static VisualElement AddRow(VisualElement parent)
        {
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            parent.Add(row);
            return row;
        }

        private static Label AddStatusLabel(VisualElement parent)
        {
            var label = new Label();
            label.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(label);
            return label;
        }

        private void AddChoice(VisualElement parent, string label, string[] choices, int index, Action<int> set)
        {
            var field = new DropdownField(label, new List<string>(choices), index >= 0 && index < choices.Length ? index : 0);
            field.RegisterValueChangedCallback(change => Change(() => set(Array.IndexOf(choices, change.newValue))));
            parent.Add(field);
        }

        private TextField AddText(VisualElement parent, string label, string value, Action<string> set, Action after = null)
        {
            var field = new TextField(label) { isDelayed = true, value = value ?? string.Empty };
            field.RegisterValueChangedCallback(change => Change(() => set(change.newValue), after));
            parent.Add(field);
            return field;
        }

        private void AddNumber<T>(VisualElement parent, TextValueField<T> field, T value,
            Func<T, bool> valid, string message, Action<T> set, Action after = null)
        {
            field.SetValueWithoutNotify(value);
            field.isDelayed = true;
            var help = new HelpBox(message, HelpBoxMessageType.Warning);
            help.style.display = DisplayStyle.None;
            field.RegisterValueChangedCallback(change =>
            {
                var accepted = valid(change.newValue);
                help.style.display = accepted ? DisplayStyle.None : DisplayStyle.Flex;
                if (accepted)
                    Change(() => set(change.newValue), after);
                else
                    field.SetValueWithoutNotify(change.previousValue);
            });
            parent.Add(field);
            parent.Add(help);
        }

        private void Change(Action set, Action after = null)
        {
            set();
            save();
            after?.Invoke();
        }

        private sealed class ChannelControls
        {
            public AIChannel Channel;
            public Label Status;
            public CancellationTokenSource StatusQuery;
            public Button Fetch;
            public ToolbarMenu ModelMenu;
            public Label ModelStatus;
            public CancellationTokenSource ModelQuery;
        }
    }
}
