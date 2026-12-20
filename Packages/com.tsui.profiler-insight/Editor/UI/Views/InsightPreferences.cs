using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Tsui.ProfilerInsight.AI;
using Tsui.ProfilerInsight.Core;
using Tsui.ProfilerInsight.Detection;
using Tsui.ProfilerInsight.Settings;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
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
                activateHandler = (searchContext, root) =>
                {
                    var settings = InsightSettings.instance;
                    var keys = new ApiKeys(new EditorPrefsApiKeyStore());
                    var factory = new AIProviderFactory(keys);
                    view = new InsightSettingsView(settings.Values, keys, settings.SaveChanges,
                        InsightSession.ApplyCurrentDetectionSettings, channel => factory.CreateProvider(channel, settings.Values));
                    root.Add(view.Element);
                    _ = view.RefreshStatuses();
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
        private const float LabelWidth = 205;
        private static readonly TimeSpan ModelTimeout = TimeSpan.FromSeconds(30);
        private static readonly AIModelInfo CustomModelChoice = new AIModelInfo(null);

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
            AddField(section, monitoring);
            // 工具栏也可修改监控开关。
            monitoring.schedule.Execute(() => monitoring.SetValueWithoutNotify(settings.monitoringEnabled)).Every(250);

            var mode = new EnumField("Mode", settings.mode);
            mode.RegisterValueChangedCallback(change => Change(() => settings.mode = (DetectionMode)change.newValue, applyDetection));
            AddField(section, mode);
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

            section.Add(new Button(() => _ = RefreshStatuses()) { text = "Refresh" });
            BuildCli(section, AIChannel.ClaudeCli, "Claude Code CLI", settings.claudeExecutablePath,
                value => settings.claudeExecutablePath = value, () => settings.claudeModel, value => settings.claudeModel = value,
                () => settings.claudeEffort, value => settings.claudeEffort = value);
            BuildCli(section, AIChannel.CodexCli, "Codex CLI", settings.codexExecutablePath,
                value => settings.codexExecutablePath = value, () => settings.codexModel, value => settings.codexModel = value,
                () => settings.codexEffort, value => settings.codexEffort = value);
            BuildHttp(section, AIChannel.DeepSeek, "DeepSeek API");
            BuildHttp(section, AIChannel.OpenAICompatible, "OpenAI Compatible API");
        }

        private void BuildCli(VisualElement parent, AIChannel channel, string title, string path, Action<string> setPath,
            Func<string> getModel, Action<string> setModel, Func<string> getEffort, Action<string> setEffort)
        {
            var section = AddSection(parent, title);
            var controls = AddChannel(section, channel);
            AddText(section, "Executable Path", path, setPath, () => _ = RefreshChannel(controls));
            BuildModelFields(section, controls, getModel, setModel, getEffort, setEffort, "Default");
        }

        private void BuildHttp(VisualElement parent, AIChannel channel, string title)
        {
            var section = AddSection(parent, title);
            var controls = AddChannel(section, channel);
            var deepSeek = channel == AIChannel.DeepSeek;
            var environmentVariable = GetKeyEnvironmentVariable(channel);

            var keyRow = AddRow(section);
            var keyField = new TextField("API Key") { isPasswordField = true, isDelayed = true };
            keyField.SetValueWithoutNotify(keys.ReadStored(channel) ?? string.Empty);
            keyField.SetEnabled(string.IsNullOrWhiteSpace(environmentVariable));
            keyField.style.flexGrow = 1;
            AddField(keyRow, keyField);
            keyField.RegisterValueChangedCallback(change =>
            {
                keys.Save(channel, change.newValue);
                _ = RefreshChannel(controls);
            });
            keyRow.Add(new Button(() =>
            {
                keys.Clear(channel);
                keyField.SetValueWithoutNotify(string.Empty);
                _ = RefreshChannel(controls);
            }) { text = "Clear" });

            if (deepSeek)
            {
                BuildModelFields(section, controls, () => settings.DeepSeekModel, value => settings.deepSeekModel = value,
                    () => settings.deepSeekEffort, value => settings.deepSeekEffort = value, null);
            }
            else
            {
                AddText(section, "Base URL", settings.openAICompatibleBaseUrl,
                    value => settings.openAICompatibleBaseUrl = value, () => _ = RefreshChannel(controls));
                BuildModelFields(section, controls, () => settings.openAICompatibleModel, value => settings.openAICompatibleModel = value,
                    () => settings.openAICompatibleEffort, value => settings.openAICompatibleEffort = value, "Not set");
            }

            var advanced = AddSection(section, "Advanced", !string.IsNullOrWhiteSpace(environmentVariable));
            AddStatusLabel(advanced).text = "Read the API key from an environment variable instead of the key stored in Unity preferences. " +
                "When set, the API Key field above is ignored.";
            AddText(advanced, "Environment Variable", environmentVariable, value =>
            {
                if (deepSeek)
                    settings.deepSeekKeyEnvironmentVariable = value;
                else
                    settings.openAICompatibleKeyEnvironmentVariable = value;
                keyField.SetEnabled(string.IsNullOrWhiteSpace(value));
            }, () => _ = RefreshChannel(controls));
        }

        private void BuildModelFields(VisualElement section, ChannelControls controls, Func<string> getModel, Action<string> setModel,
            Func<string> getEffort, Action<string> setEffort, string emptyModelLabel)
        {
            controls.GetModel = getModel;
            controls.GetEffort = getEffort;
            controls.SetEffort = setEffort;
            controls.EmptyModel = emptyModelLabel == null ? null : new AIModelInfo(string.Empty);

            string FormatModel(AIModelInfo choice) => choice == CustomModelChoice ? "Custom…" :
                choice == controls.EmptyModel ? emptyModelLabel : choice?.Id;
            string FormatEffort(string choice) => choice == string.Empty ? controls.DefaultEffortLabel : choice;

            controls.Model = new PopupField<AIModelInfo>("Model", new List<AIModelInfo> { CustomModelChoice }, 0, FormatModel, FormatModel);
            controls.CustomModel = new TextField("Custom Model") { isDelayed = true };
            controls.CustomModel.style.display = DisplayStyle.None;
            controls.Effort = new PopupField<string>("Reasoning Effort", new List<string> { string.Empty }, 0, FormatEffort, FormatEffort);
            AddField(section, controls.Model);
            AddField(section, controls.CustomModel);
            AddField(section, controls.Effort);
            controls.ModelStatus = AddStatusLabel(section, "model-status");
            SetModelStatus(controls, string.Empty);
            RebuildModelChoices(controls);
            RebuildEffortChoices(controls);

            void SelectModel(string model)
            {
                controls.CustomModel.style.display = DisplayStyle.None;
                setModel(model);
                RebuildModelChoices(controls);
                RebuildEffortChoices(controls);
                save();
                // CLI 的登录状态与模型无关，可复用正在进行的状态查询。
                if (!controls.IsCli || controls.StatusQuery == null)
                    _ = RefreshStatus(controls);
            }

            controls.Model.RegisterValueChangedCallback(change =>
            {
                if (change.newValue != CustomModelChoice)
                {
                    SelectModel(change.newValue.Id);
                    return;
                }

                controls.CustomModel.SetValueWithoutNotify(string.Empty);
                controls.CustomModel.style.display = DisplayStyle.Flex;
                controls.CustomModel.schedule.Execute(() =>
                {
                    if (controls.Model.value == CustomModelChoice)
                        controls.CustomModel.Q(className: TextField.inputUssClassName)?.Focus();
                });
            });
            controls.CustomModel.RegisterValueChangedCallback(change =>
            {
                if (controls.Model.value != CustomModelChoice)
                    return;
                var model = change.newValue.Trim();
                if (model.Length != 0)
                    SelectModel(model);
                else
                    CancelCustomModel(controls);
            });
            void CancelIfEmpty()
            {
                // 延迟文本提交空串时不会产生值变化事件。
                controls.CustomModel.schedule.Execute(() =>
                {
                    if (controls.Model.value == CustomModelChoice && controls.CustomModel.value.Length == 0)
                        CancelCustomModel(controls);
                });
            }

            controls.CustomModel.RegisterCallback<KeyDownEvent>(change =>
            {
                if (change.keyCode == KeyCode.Return || change.keyCode == KeyCode.KeypadEnter)
                    CancelIfEmpty();
            }, TrickleDown.TrickleDown);
            controls.CustomModel.RegisterCallback<FocusOutEvent>(change =>
            {
                if (!(change.relatedTarget is VisualElement target) || !controls.CustomModel.Contains(target))
                    CancelIfEmpty();
            });
            controls.Effort.RegisterValueChangedCallback(change => Change(() => setEffort(change.newValue)));
        }

        private static void CancelCustomModel(ChannelControls controls)
        {
            controls.CustomModel.style.display = DisplayStyle.None;
            RebuildModelChoices(controls);
        }

        private static void RebuildModelChoices(ChannelControls controls)
        {
            var choices = new List<AIModelInfo>();
            if (controls.EmptyModel != null)
                choices.Add(controls.EmptyModel);
            if (controls.Catalog != null)
                choices.AddRange(controls.Catalog.Models);

            var model = controls.GetModel();
            var selected = string.IsNullOrWhiteSpace(model) ? controls.EmptyModel : choices.Find(choice => choice.Id == model);
            if (selected == null)
            {
                selected = new AIModelInfo(model);
                choices.Add(selected);
            }

            choices.Add(CustomModelChoice);
            controls.Model.choices = choices;
            controls.Model.SetValueWithoutNotify(controls.CustomModel.style.display.value == DisplayStyle.Flex ? CustomModelChoice : selected);
        }

        private static bool RebuildEffortChoices(ChannelControls controls)
        {
            var modelId = controls.GetModel();
            var model = controls.Catalog?.Models.FirstOrDefault(choice => choice.Id == modelId);
            var hasModelEfforts = model?.Efforts.Count > 0;
            var choices = new List<string> { string.Empty };
            choices.AddRange(hasModelEfforts ? model.Efforts : controls.ChannelEfforts);

            var effort = controls.GetEffort() ?? string.Empty;
            var reset = false;
            if (!choices.Contains(effort))
            {
                if (hasModelEfforts)
                {
                    effort = string.Empty;
                    controls.SetEffort(effort);
                    reset = true;
                }
                else
                {
                    choices.Add(effort);
                }
            }

            controls.DefaultEffortLabel = string.IsNullOrWhiteSpace(model?.DefaultEffort) ? "Default" : $"Default ({model.DefaultEffort})";
            controls.Effort.choices = choices;
            controls.Effort.SetValueWithoutNotify(effort);
            return reset;
        }

        internal Task RefreshStatuses() => Task.WhenAll(channels.Select(RefreshChannel));

        private async Task RefreshChannel(ChannelControls controls)
        {
            if (disposed)
                return;

            controls.ModelQuery?.Cancel();
            controls.StatusQuery?.Cancel();
            var query = new CancellationTokenSource();
            controls.ModelQuery = query;
            controls.Catalog = null;
            SetModelStatus(controls, string.Empty);
            RebuildModelChoices(controls);
            try
            {
                var provider = createProvider(controls.Channel);
                var source = (IAIModelCatalogSource)provider;
                controls.ChannelEfforts = source.Efforts;
                RebuildEffortChoices(controls);

                var status = RefreshStatus(controls, provider);
                await Task.WhenAll(status, LoadModels(controls, source, status, query.Token));
            }
            catch (Exception error)
            {
                if (!disposed && !query.IsCancellationRequested)
                {
                    RebuildEffortChoices(controls);
                    controls.Status.text = error is AIProviderException ? error.Message : "Could not check the channel status.";
                }
            }
            finally
            {
                if (controls.ModelQuery == query)
                    controls.ModelQuery = null;
                query.Dispose();
            }
        }

        private async Task<AIAvailability?> RefreshStatus(ChannelControls controls, IAIProvider provider = null)
        {
            if (disposed)
                return null;
            controls.StatusQuery?.Cancel();
            var query = new CancellationTokenSource();
            controls.StatusQuery = query;
            controls.Status.text = "Checking status…";
            try
            {
                provider ??= createProvider(controls.Channel);
                var status = await Task.Run(() => provider.GetStatus(query.Token), query.Token);
                if (disposed || query.IsCancellationRequested)
                    return null;
                controls.Status.text = status.Message;
                return status.Availability;
            }
            catch (OperationCanceledException) when (query.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error)
            {
                if (!disposed && !query.IsCancellationRequested)
                    controls.Status.text = error is AIProviderException ? error.Message : "Could not check the channel status.";
                return null;
            }
            finally
            {
                if (controls.StatusQuery == query)
                    controls.StatusQuery = null;
                query.Dispose();
            }
        }

        private async Task LoadModels(ChannelControls controls, IAIModelCatalogSource source, Task<AIAvailability?> status,
            CancellationToken cancellation)
        {
            try
            {
                var canLoad = controls.IsCli
                    ? await status == AIAvailability.Available
                    : (controls.Channel == AIChannel.DeepSeek || !string.IsNullOrWhiteSpace(settings.openAICompatibleBaseUrl))
                      && keys.Resolve(controls.Channel, GetKeyEnvironmentVariable(controls.Channel)).Value != null;
                if (disposed || cancellation.IsCancellationRequested || !canLoad)
                    return;

                SetModelStatus(controls, "Loading models…");
                var catalog = await Task.Run(() => source.FetchModels(ModelTimeout, cancellation), cancellation);
                if (disposed || cancellation.IsCancellationRequested)
                    return;

                controls.Catalog = catalog;
                RebuildModelChoices(controls);
                if (RebuildEffortChoices(controls))
                    save();
                SetModelStatus(controls, catalog.Models.Count == 0
                    ? "No models were returned. Choose Custom… to enter a model."
                    : string.Empty);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
            catch (Exception error)
            {
                if (!disposed && !cancellation.IsCancellationRequested)
                    SetModelStatus(controls, error is AIProviderException ? error.Message : "Could not load models.");
            }
        }

        private string GetKeyEnvironmentVariable(AIChannel channel) => channel == AIChannel.DeepSeek
            ? settings.deepSeekKeyEnvironmentVariable : settings.openAICompatibleKeyEnvironmentVariable;

        private static void SetModelStatus(ChannelControls controls, string message)
        {
            controls.ModelStatus.text = message;
            controls.ModelStatus.style.display = message.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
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
            var controls = new ChannelControls { Channel = channel, Status = AddStatusLabel(section, "channel-status") };
            channels.Add(controls);
            return controls;
        }

        private static Foldout AddSection(VisualElement parent, string label, bool expanded = true)
        {
            var section = new Foldout { text = label, value = expanded };
            section.style.marginBottom = 4;
            // 子分节与同页其他字段共用标签列。
            if (parent is Foldout)
                section.contentContainer.style.marginLeft = 0;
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

        private static Label AddStatusLabel(VisualElement parent, string name = null)
        {
            var label = new Label { name = name };
            label.style.whiteSpace = WhiteSpace.Normal;
            parent.Add(label);
            return label;
        }

        private void AddChoice(VisualElement parent, string label, string[] choices, int index, Action<int> set)
        {
            var field = new DropdownField(label, new List<string>(choices), index >= 0 && index < choices.Length ? index : 0);
            field.RegisterValueChangedCallback(change => Change(() => set(Array.IndexOf(choices, change.newValue))));
            AddField(parent, field);
        }

        private TextField AddText(VisualElement parent, string label, string value, Action<string> set, Action after = null)
        {
            var field = new TextField(label) { isDelayed = true, value = value ?? string.Empty };
            field.RegisterValueChangedCallback(change => Change(() => set(change.newValue), after));
            AddField(parent, field);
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
            AddField(parent, field);
            parent.Add(help);
        }

        private static void AddField<T>(VisualElement parent, BaseField<T> field)
        {
            var label = field.labelElement.style;
            label.width = LabelWidth;
            label.minWidth = LabelWidth;
            label.maxWidth = LabelWidth;
            label.flexShrink = 0;
            parent.Add(field);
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
            public Label ModelStatus;
            public CancellationTokenSource ModelQuery;
            public AIModelCatalog Catalog;
            public IReadOnlyList<string> ChannelEfforts = Array.Empty<string>();
            public Func<string> GetModel;
            public Func<string> GetEffort;
            public Action<string> SetEffort;
            public AIModelInfo EmptyModel;
            public PopupField<AIModelInfo> Model;
            public TextField CustomModel;
            public PopupField<string> Effort;
            public string DefaultEffortLabel = "Default";

            public bool IsCli => Channel == AIChannel.ClaudeCli || Channel == AIChannel.CodexCli;
        }
    }
}
