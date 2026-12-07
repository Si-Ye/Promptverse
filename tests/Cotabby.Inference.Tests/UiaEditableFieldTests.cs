using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Threading;
using Cotabby.Win32.Focus;

namespace Cotabby.Inference.Tests;

public sealed class UiaEditableFieldTests
{
    [Fact]
    public async Task CurrentAndCachedPatternsExcludeReadOnlyTextAndRichTextWithoutBlockingWritableControls()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var panel = new StackPanel();
                foreach (bool readOnly in new[] { false, true })
                {
                    Add("Text" + readOnly, new TextBox { Text = "Synthetic QA field", IsReadOnly = readOnly });
                    Add("Rich" + readOnly, new RichTextBox(new FlowDocument(new Paragraph(new Run("Synthetic QA field")))) { IsReadOnly = readOnly });
                }
                void Add(string id, TextBoxBase control) { AutomationProperties.SetAutomationId(control, id); panel.Children.Add(control); }
                var password = new PasswordBox();
                AutomationProperties.SetAutomationId(password, "Password");
                panel.Children.Add(password);
                var window = new Window { Content = panel, Width = 360, Height = 260, Left = -10000, Top = -10000,
                    Opacity = 0, ShowActivated = false, ShowInTaskbar = false, Title = "Synthetic UIA test controls" };
                window.Loaded += async (_, _) =>
                {
                    try
                    {
                        var handle = new WindowInteropHelper(window).Handle;
                        await Task.Run(() =>
                        {
                            // Query only this synthetic window, never the real focused field.
                            var root = AutomationElement.FromHandle(handle);
                            var decide = typeof(UiaFocusTracker).GetMethod("IsEditableField", BindingFlags.Static | BindingFlags.NonPublic)!;
                            var makeCache = typeof(UiaFocusTracker).GetMethod("BuildFocusCache", BindingFlags.Static | BindingFlags.NonPublic)!;
                            foreach (var (id, expected) in new[] { ("TextFalse", true), ("TextTrue", false), ("RichFalse", true), ("RichTrue", false) })
                            {
                                var element = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                                Assert.NotNull(element);
                                Assert.Equal(expected, (bool)decide.Invoke(null, [element, element.Current, false])!);
                                var cached = element.GetUpdatedCache((CacheRequest)makeCache.Invoke(null, null)!);
                                Assert.Equal(expected, (bool)decide.Invoke(null, [cached, cached.Cached, true])!);
                            }
                            var secure = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Password"));
                            Assert.True(secure.Current.IsPassword);
                        });
                        done.TrySetResult();
                    }
                    catch (Exception ex) { done.TrySetException(ex); }
                    finally { window.Close(); Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background); }
                };
                window.Show();
                Dispatcher.Run();
            }
            catch (Exception ex) { done.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(45));
    }
}
