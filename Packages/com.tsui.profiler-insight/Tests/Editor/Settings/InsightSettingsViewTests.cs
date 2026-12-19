using System;
using System.Linq;
using NUnit.Framework;
using Tsui.ProfilerInsight.Settings;
using Tsui.ProfilerInsight.Tests.Preview;
using Tsui.ProfilerInsight.UI.Views;
using UnityEditor;
using UnityEngine;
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
                "Detection", "Storage", "AI", "Claude Code CLI", "Codex CLI", "DeepSeek API", "OpenAI Compatible API"
            }));
            Assert.That(passwordFields.Count(), Is.EqualTo(2));
            Assert.That(view.Element.Query<Button>().ToList().Count(button => button.text == "Fetch Models"), Is.EqualTo(2));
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

        private static InsightSettingsView Create(InsightSettingsValues settings, Action save, Action applyDetection)
        {
            return new InsightSettingsView(settings, new ApiKeys(new MemoryApiKeyStore(), _ => null),
                save, applyDetection, _ => throw new AssertionException("Unexpected provider query."));
        }
    }
}
