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
        private const string StyleSheetPath = "Packages/com.tsui.profiler-insight/Editor/UI/Styles/InsightPreferences.uss";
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
            Element = new ScrollView { viewDataKey = "profiler-insight-preferences" };
            Element.AddToClassList("insight-settings-page");
            var styleSheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(StyleSheetPath);
            if (styleSheet != null)
                Element.styleSheets.Add(styleSheet);
            else
                Element.style.flexGrow = 1;
            Element.RegisterCallback<DetachFromPanelEvent>(_ => Dispose());
            BuildDetection(AddTopSection("Detection", "detection"));
            BuildStorage(AddTopSection("Storage", "storage"));
            BuildAI(AddTopSection("AI", "ai"));
        }

        public VisualElement Element { get; }

        private void BuildDetection(VisualElement section)
        {
            var monitoring = new Toggle { name = "enable-monitoring", value = settings.monitoringEnabled };
            monitoring.RegisterValueChangedCallback(change => Change(() => settings.monitoringEnabled = change.newValue, applyDetection));
            AddField(section, "Enable Monitoring", monitoring);
            // 工具栏也可修改监控开关。
            monitoring.schedule.Execute(() => monitoring.SetValueWithoutNotify(settings.monitoringEnabled)).Every(250);

            var mode = new EnumField(null, settings.mode) { name = "detection-mode" };
            mode.RegisterValueChangedCallback(change => Change(() => settings.mode = (DetectionMode)change.newValue, applyDetection));
            AddField(section, "Mode", mode);
            AddNumber(section, "Fixed Threshold (ms)", new FloatField { name = "fixed-threshold" }, settings.fixedThresholdMs,
                value => value > 0 && !float.IsInfinity(value), "Enter a finite value greater than zero.",
                value => settings.fixedThresholdMs = value, applyDetection);
            AddNumber(section, "Dynamic Multiplier", new FloatField { name = "dynamic-multiplier" }, settings.dynamicMultiplier,
                value => value > 0 && !float.IsInfinity(value), "Enter a finite value greater than zero.",
                value => settings.dynamicMultiplier = value, applyDetection);
            AddNumber(section, "Target Frame Rate", new IntegerField { name = "target-frame-rate" }, settings.targetFrameRate,
                value => value > 0, "Enter a frame rate greater than zero.", value => settings.targetFrameRate = value, applyDetection);
            AddNumber(section, "Baseline Window", new IntegerField { name = "baseline-window" }, settings.baselineWindow,
                value => value >= Math.Max(1, settings.minBaselineFrames) && value <= 100000,
                "Enter a window between the minimum baseline frame count and 100,000.",
                value => settings.baselineWindow = value, applyDetection);
            AddNumber(section, "Minimum Baseline Frames", new IntegerField { name = "minimum-baseline-frames" }, settings.minBaselineFrames,
                value => value > 0 && value <= settings.baselineWindow, "Enter a frame count between 1 and the baseline window.",
                value => settings.minBaselineFrames = value, applyDetection);
            AddNumber(section, "Maximum Segment Frames", new IntegerField { name = "maximum-segment-frames" }, settings.maxSegmentFrames,
                value => value > 0, "Enter a frame count greater than zero.", value => settings.maxSegmentFrames = value, applyDetection);
        }

        private void BuildStorage(VisualElement section)
        {
            section.Add(new HelpBox("Storage changes take effect after the next script reload or editor restart.", HelpBoxMessageType.Info));
            AddText(section, "Data Directory", "data-directory", settings.dataDirectory, value => settings.dataDirectory = value);
            AddNumber(section, "Maximum Records per Session", new IntegerField { name = "max-records" }, settings.maxRecords,
                value => value >= 0, "Enter zero or a positive record limit.", value => settings.maxRecords = value);
            AddNumber(section, "Maximum Sessions", new IntegerField { name = "max-sessions" }, settings.maxSessions,
                value => value > 0, "Enter a session limit greater than zero.", value => settings.maxSessions = value);
        }

        private void BuildAI(VisualElement section)
        {
            AddChoice(section, "Default Channel", "default-channel",
                new[] { "Auto", "Claude Code CLI", "Codex CLI", "DeepSeek API", "OpenAI Compatible API" },
                (int)settings.defaultAIChannel, index => settings.defaultAIChannel = (AIChannel)index, UpdateInUse);
            AddNumber(section, "Request Timeout (seconds)", new IntegerField { name = "request-timeout" }, settings.aiRequestTimeoutSeconds,
                value => value > 0 && value <= int.MaxValue / 1000, "Enter a timeout between 1 and 2,147,483 seconds.",
                value => settings.aiRequestTimeoutSeconds = value);
            AddChoice(section, "Report Language", "report-language", new[] { "English", "Simplified Chinese" },
                (int)settings.reportLanguage, index => settings.reportLanguage = (AIReportLanguage)index);

            var sourceAccess = new Toggle { name = "source-access", value = settings.aiSourceAccess };
            var traceAuthors = new Toggle { name = "trace-authors", value = settings.aiTraceAuthors };
            traceAuthors.SetEnabled(settings.aiSourceAccess);
            sourceAccess.RegisterValueChangedCallback(change =>
            {
                if (change.target != sourceAccess)
                    return;
                Change(() => settings.aiSourceAccess = change.newValue, () => traceAuthors.SetEnabled(change.newValue));
            });
            AddField(section, "Read Project Source", sourceAccess);
            ((INotifyValueChanged<string>)AddHint(section)).SetValueWithoutNotify(
                "Lets the AI read files in this project (scripts, shaders, settings, and package sources) so it can point to specific code and propose fixes. " +
                "File contents it reads are sent to the selected AI provider. Turn this off to send only profiling statistics and marker names.");

            traceAuthors.RegisterValueChangedCallback(change =>
            {
                if (change.target == traceAuthors)
                    Change(() => settings.aiTraceAuthors = change.newValue);
            });
            AddField(section, "Trace Authors", traceAuthors);
            ((INotifyValueChanged<string>)AddHint(section)).SetValueWithoutNotify(
                "Sends the commit authors, messages, and diffs of the reported code to the AI provider to find who introduced the problem. " +
                "Requires Read Project Source and adds one more AI request per analysis.");

            var heading = new VisualElement();
            heading.AddToClassList("insight-settings__channels-heading");
            var title = new Label("Channels");
            title.AddToClassList("insight-settings__channels-title");
            heading.Add(title);
            heading.Add(new Button(() => _ = RefreshStatuses()) { text = "Refresh" });
            section.Add(heading);
            BuildCli(section, AIChannel.ClaudeCli, "claude", "Claude Code CLI", settings.claudeExecutablePath,
                value => settings.claudeExecutablePath = value, () => settings.claudeModel, value => settings.claudeModel = value,
                () => settings.claudeEffort, value => settings.claudeEffort = value);
            BuildCli(section, AIChannel.CodexCli, "codex", "Codex CLI", settings.codexExecutablePath,
                value => settings.codexExecutablePath = value, () => settings.codexModel, value => settings.codexModel = value,
                () => settings.codexEffort, value => settings.codexEffort = value);
            BuildHttp(section, AIChannel.DeepSeek, "deepseek", "DeepSeek API");
            BuildHttp(section, AIChannel.OpenAICompatible, "openai", "OpenAI Compatible API");
            UpdateInUse();
        }

        private void BuildCli(VisualElement parent, AIChannel channel, string name, string title, string path, Action<string> setPath,
            Func<string> getModel, Action<string> setModel, Func<string> getEffort, Action<string> setEffort)
        {
            var section = AddSection(parent, title, name);
            var controls = AddChannel(section, channel, name);
            BuildModelFields(section, controls, getModel, setModel, getEffort, setEffort, "Default");

            var advanced = AddSection(section, "Advanced", name + "-advanced", !string.IsNullOrWhiteSpace(path));
            AddHint(advanced).text = "Leave empty to find the CLI automatically. Set a path to use a specific installation.";
            var field = AddText(advanced, "Executable Path", name + "-path", path, setPath, () => _ = RefreshChannel(controls));
            controls.ExecutablePath = field;
            controls.PathPlaceholder = new Label { name = name + "-path-placeholder", pickingMode = PickingMode.Ignore };
            controls.PathPlaceholder.AddToClassList("insight-settings__path-placeholder");
            field.Q(className: "unity-base-field__input").Add(controls.PathPlaceholder);
            controls.PathHint = AddHint(advanced, name + "-path-hint");
            SetExecutableLocation(controls, null);

            field.RegisterCallback<FocusInEvent>(_ =>
            {
                controls.PathHasFocus = true;
                UpdatePathPlaceholder(controls);
            }, TrickleDown.TrickleDown);
            field.RegisterCallback<FocusOutEvent>(evt =>
            {
                controls.PathHasFocus = evt.relatedTarget is VisualElement next && (next == field || field.Contains(next));
                UpdatePathPlaceholder(controls);
            }, TrickleDown.TrickleDown);
        }

        private void BuildHttp(VisualElement parent, AIChannel channel, string name, string title)
        {
            var section = AddSection(parent, title, name);
            var controls = AddChannel(section, channel, name);
            var deepSeek = channel == AIChannel.DeepSeek;
            var environmentVariable = GetKeyEnvironmentVariable(channel);

            var keyField = new TextField { name = name + "-api-key", isPasswordField = true, isDelayed = true };
            keyField.SetValueWithoutNotify(keys.ReadStored(channel) ?? string.Empty);
            keyField.SetEnabled(string.IsNullOrWhiteSpace(environmentVariable));
            var keyRow = AddField(section, "API Key", keyField);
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
                AddText(section, "Base URL", name + "-base-url", settings.openAICompatibleBaseUrl,
                    value => settings.openAICompatibleBaseUrl = value, () => _ = RefreshChannel(controls));
                BuildModelFields(section, controls, () => settings.openAICompatibleModel, value => settings.openAICompatibleModel = value,
                    () => settings.openAICompatibleEffort, value => settings.openAICompatibleEffort = value, "Not set");
            }

            var advanced = AddSection(section, "Advanced", name + "-advanced", !string.IsNullOrWhiteSpace(environmentVariable));
            AddHint(advanced).text = "Read the API key from an environment variable instead of the key stored in Unity preferences. " +
                "When set, the API Key field above is ignored.";
            AddText(advanced, "Environment Variable", name + "-key-env", environmentVariable, value =>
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

            controls.Model = new PopupField<AIModelInfo>(null, new List<AIModelInfo> { CustomModelChoice }, 0, FormatModel, FormatModel)
            {
                name = controls.Name + "-model"
            };
            controls.CustomModel = new TextField { name = controls.Name + "-custom-model", isDelayed = true };
            controls.Effort = new PopupField<string>(null, new List<string> { string.Empty }, 0, FormatEffort, FormatEffort)
            {
                name = controls.Name + "-effort"
            };
            AddField(section, "Model", controls.Model);
            controls.CustomModelRow = AddField(section, "Custom Model", controls.CustomModel);
            controls.CustomModelRow.style.display = DisplayStyle.None;
            AddField(section, "Reasoning Effort", controls.Effort);
            controls.ModelStatus = AddHint(section, "model-status");
            SetModelStatus(controls, string.Empty);
            RebuildModelChoices(controls);
            RebuildEffortChoices(controls);

            void SelectModel(string model)
            {
                controls.CustomModelRow.style.display = DisplayStyle.None;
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
                controls.CustomModelRow.style.display = DisplayStyle.Flex;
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
            controls.CustomModelRow.style.display = DisplayStyle.None;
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
            controls.Model.SetValueWithoutNotify(controls.CustomModelRow.style.display.value == DisplayStyle.Flex ? CustomModelChoice : selected);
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
            if (controls.IsCli)
                SetExecutableLocation(controls, null);
            SetModelStatus(controls, string.Empty);
            RebuildModelChoices(controls);
            try
            {
                var provider = createProvider(controls.Channel);
                var source = (IAIModelCatalogSource)provider;
                controls.ChannelEfforts = source.Efforts;
                RebuildEffortChoices(controls);

                var status = RefreshStatus(controls, provider);
                await Task.WhenAll(status, LoadModels(controls, source, status, query.Token),
                    LoadExecutableLocation(controls, provider, query.Token));
            }
            catch (Exception error)
            {
                if (!disposed && !query.IsCancellationRequested)
                {
                    RebuildEffortChoices(controls);
                    ShowStatusError(controls, error);
                }
            }
            finally
            {
                if (controls.ModelQuery == query)
                    controls.ModelQuery = null;
                query.Dispose();
            }
        }

        private async Task LoadExecutableLocation(ChannelControls controls, IAIProvider provider, CancellationToken cancellation)
        {
            if (!controls.IsCli || !(provider is ICliExecutableSource source))
                return;

            CliExecutableLocation location;
            try
            {
                location = await Task.Run(source.LocateExecutable, cancellation);
            }
            catch (Exception)
            {
                // 定位提示不可用时，保留独立刷新的通道状态与模型目录。
                return;
            }

            if (!disposed && !cancellation.IsCancellationRequested)
                SetExecutableLocation(controls, location);
        }

        private static void SetExecutableLocation(ChannelControls controls, CliExecutableLocation? location)
        {
            var configured = !string.IsNullOrWhiteSpace(controls.ExecutablePath.value);
            var path = location?.Path;
            var found = !string.IsNullOrEmpty(path);
            // 占位文字位于输入框内部，赋值必须不派发 ChangeEvent，否则会冒泡到所属字段被当成用户输入。
            ((INotifyValueChanged<string>)controls.PathPlaceholder).SetValueWithoutNotify(
                !configured && location.HasValue ? (found ? path : "Not found") : string.Empty);
            controls.ExecutablePath.tooltip = controls.PathPlaceholder.text;
            UpdatePathPlaceholder(controls);

            var hint = controls.PathHint;
            hint.text = configured && location.HasValue && !location.Value.IsConfigured
                ? (found ? $"The configured path was not found. Using {path}." : "The configured path was not found.")
                : string.Empty;
            hint.style.display = hint.text.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private static void UpdatePathPlaceholder(ChannelControls controls)
        {
            controls.PathPlaceholder.style.display = !controls.PathHasFocus &&
                string.IsNullOrEmpty(controls.ExecutablePath.value) && !string.IsNullOrEmpty(controls.PathPlaceholder.text)
                ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private async Task<AIAvailability?> RefreshStatus(ChannelControls controls, IAIProvider provider = null)
        {
            if (disposed)
                return null;
            controls.StatusQuery?.Cancel();
            var query = new CancellationTokenSource();
            controls.StatusQuery = query;
            ShowStatus(controls, "TestNormal", "Checking…");
            try
            {
                provider ??= createProvider(controls.Channel);
                var status = await Task.Run(() => provider.GetStatus(query.Token), query.Token);
                if (disposed || query.IsCancellationRequested)
                    return null;
                controls.Availability = status.Availability;
                var (icon, text) = status.Availability switch
                {
                    AIAvailability.Available => ("TestPassed", "Available"),
                    AIAvailability.NotSignedIn => ("console.warnicon.sml", "Not signed in"),
                    AIAvailability.NotConfigured => ("TestNormal", "Not configured"),
                    AIAvailability.NotInstalled => ("TestNormal", "Not installed"),
                    _ => ("console.erroricon.sml", "Unavailable")
                };
                ShowStatus(controls, icon, text, status.Availability == AIAvailability.Available ? null : status.Message);
                UpdateInUse();
                return status.Availability;
            }
            catch (OperationCanceledException) when (query.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception error)
            {
                if (!disposed && !query.IsCancellationRequested)
                    ShowStatusError(controls, error);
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

        private ChannelControls AddChannel(Foldout section, AIChannel channel, string name)
        {
            section.viewDataKey = "profiler-insight-" + name;
            section.AddToClassList("insight-settings__card");
            section.contentContainer.AddToClassList("insight-settings__card-body");
            var header = section.Q<Toggle>();
            header.AddToClassList("insight-settings__card-header");

            var inUse = new Label("In use") { name = "in-use", pickingMode = PickingMode.Ignore };
            inUse.AddToClassList("insight-settings__badge");
            header.Add(inUse);
            var icon = new Image { scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            icon.AddToClassList("insight-settings__status-icon");
            header.Add(icon);
            var status = new Label { name = "channel-status", pickingMode = PickingMode.Ignore };
            status.AddToClassList("insight-settings__status");
            header.Add(status);

            var controls = new ChannelControls
            {
                Channel = channel,
                Name = name,
                InUse = inUse,
                StatusIcon = icon,
                Status = status,
                StatusHint = AddHint(section, "channel-status-hint")
            };
            ShowStatus(controls, "TestNormal", "Checking…");
            channels.Add(controls);
            return controls;
        }

        private void ShowStatusError(ChannelControls controls, Exception error)
        {
            controls.Availability = null;
            ShowStatus(controls, "console.erroricon.sml", "Unavailable",
                error is AIProviderException ? error.Message : "Could not check the channel status.");
            UpdateInUse();
        }

        private static void ShowStatus(ChannelControls controls, string icon, string text, string hint = null)
        {
            controls.StatusIcon.image = EditorGUIUtility.IconContent(icon)?.image;
            controls.Status.text = text;
            controls.StatusHint.text = hint ?? string.Empty;
            controls.StatusHint.style.display = hint == null ? DisplayStyle.None : DisplayStyle.Flex;
        }

        private void UpdateInUse()
        {
            var selected = settings.defaultAIChannel;
            if (selected == AIChannel.Auto)
                selected = channels.FirstOrDefault(channel => channel.Availability == AIAvailability.Available)?.Channel ?? AIChannel.Auto;

            foreach (var channel in channels)
                channel.InUse.style.display = channel.Channel == selected ? DisplayStyle.Flex : DisplayStyle.None;
        }

        private Foldout AddTopSection(string label, string name)
        {
            var section = AddSection(Element, label, name);
            section.viewDataKey = "profiler-insight-" + name;
            section.AddToClassList("insight-settings__section");
            section.Q<Toggle>().AddToClassList("insight-settings__section-title");
            return section;
        }

        private static Foldout AddSection(VisualElement parent, string label, string name, bool expanded = true)
        {
            var section = new Foldout { name = name, text = label, value = expanded };
            section.contentContainer.AddToClassList("insight-settings__section-body");
            parent.Add(section);
            return section;
        }

        private static Label AddHint(VisualElement parent, string name = null)
        {
            var label = new Label { name = name };
            label.AddToClassList("insight-settings__hint");
            parent.Add(label);
            return label;
        }

        private void AddChoice(VisualElement parent, string label, string name, string[] choices, int index, Action<int> set,
            Action after = null)
        {
            var field = new DropdownField(null, new List<string>(choices), index >= 0 && index < choices.Length ? index : 0)
            {
                name = name
            };
            field.RegisterValueChangedCallback(change => Change(() => set(Array.IndexOf(choices, change.newValue)), after));
            AddField(parent, label, field);
        }

        private TextField AddText(VisualElement parent, string label, string name, string value, Action<string> set, Action after = null)
        {
            var field = new TextField { name = name, isDelayed = true, value = value ?? string.Empty };
            field.RegisterValueChangedCallback(change =>
            {
                // 只处理字段自身的变化，忽略输入框内子元素冒泡上来的 ChangeEvent。
                if (change.target != field)
                    return;
                Change(() => set(change.newValue), after);
            });
            AddField(parent, label, field);
            return field;
        }

        private void AddNumber<T>(VisualElement parent, string label, TextValueField<T> field, T value,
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
            AddField(parent, label, field);
            parent.Add(help);
        }

        private static VisualElement AddField<T>(VisualElement parent, string label, BaseField<T> field)
        {
            var row = new VisualElement();
            row.AddToClassList("insight-settings__row");
            var caption = new Label(label);
            caption.AddToClassList("insight-settings__label");
            row.Add(caption);
            field.AddToClassList("insight-settings__field");
            row.Add(field);
            parent.Add(row);
            return row;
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
            public string Name;
            public AIAvailability? Availability;
            public Label InUse;
            public Image StatusIcon;
            public Label Status;
            public Label StatusHint;
            public CancellationTokenSource StatusQuery;
            public TextField ExecutablePath;
            public Label PathPlaceholder;
            public Label PathHint;
            public bool PathHasFocus;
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
            public VisualElement CustomModelRow;
            public PopupField<string> Effort;
            public string DefaultEffortLabel = "Default";

            public bool IsCli => Channel == AIChannel.ClaudeCli || Channel == AIChannel.CodexCli;
        }
    }
}
