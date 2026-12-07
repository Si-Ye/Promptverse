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
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        string stage = "starting provider";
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
                // A Window.Show can be suppressed after another test shuts down Application.Current.
                // Own a hidden HWND directly, so this provider has an independent dispatcher lifetime.
                using var source = new HwndSource(new HwndSourceParameters("Synthetic UIA test controls")
                {
                    Width = 360, Height = 260, PositionX = -10000, PositionY = -10000,
                    WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000000,
                });
                var body = new UserControl { Content = panel };
                source.RootVisual = body;
                body.Measure(new Size(360, 260));
                body.Arrange(new Rect(0, 0, 360, 260));
                body.UpdateLayout();
                var dispatcher = Dispatcher.CurrentDispatcher;
                dispatcher.BeginInvoke(() =>
                {
                    var handle = source.Handle;
                    // A dedicated MTA client queries this provider while its STA pumps messages.
                    // Cleanup explicitly targets that dispatcher, independent of client context.
                    new Thread(() =>
                    {
                        try
                        {
                            stage = "opening synthetic UIA root";
                            // Query only this synthetic window, never the real focused field.
                            var root = AutomationElement.FromHandle(handle);
                            var decide = typeof(UiaFocusTracker).GetMethod("IsEditableField", BindingFlags.Static | BindingFlags.NonPublic)!;
                            var makeCache = typeof(UiaFocusTracker).GetMethod("BuildFocusCache", BindingFlags.Static | BindingFlags.NonPublic)!;
                            foreach (var (id, expected) in new[] { ("TextFalse", true), ("TextTrue", false), ("RichFalse", true), ("RichTrue", false) })
                            {
                                stage = "querying " + id;
                                var element = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                                Assert.NotNull(element);
                                Assert.Equal(expected, (bool)decide.Invoke(null, [element, element.Current, false])!);
                                var cached = element.GetUpdatedCache((CacheRequest)makeCache.Invoke(null, null)!);
                                Assert.Equal(element.Current.IsOffscreen, cached.Cached.IsOffscreen);
                                Assert.Equal(expected, (bool)decide.Invoke(null, [cached, cached.Cached, true])!);
                            }
                            var secure = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "Password"));
                            Assert.True(secure.Current.IsPassword);
                            done.TrySetResult();
                        }
                        catch (Exception ex) { done.TrySetException(ex); }
                        finally
                        {
                            stage = "closing synthetic provider";
                            dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                        }
                    }) { IsBackground = true, Name = "Synthetic UIA MTA client" }.Start();
                }, DispatcherPriority.Loaded);
                Dispatcher.Run();
            }
            catch (Exception ex) { done.TrySetException(ex); }
            finally { exited.TrySetResult(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        try { await Task.WhenAll(done.Task, exited.Task).WaitAsync(TimeSpan.FromSeconds(45)); }
        catch (TimeoutException) { throw new TimeoutException($"Synthetic UIA timed out while {stage}; query={done.Task.Status}, providerExited={exited.Task.Status}."); }
    }
}
