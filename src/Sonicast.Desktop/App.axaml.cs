using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.Input;
using Sonicast.Audio.Windows;
using Sonicast.Core.Endpoints;
using Sonicast.Desktop.Audio;
using Sonicast.Desktop.Settings;
using Sonicast.Desktop.ViewModels;
using Sonicast.Desktop.Views;

namespace Sonicast.Desktop;

internal sealed partial class App(EventWaitHandle activation) : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sonicast");
            var store = new SettingsStore(Path.Combine(local, "desktop.json"));
            var (settings, warning) = store.Load();
            var profiles = new CalibrationStore(Path.Combine(local, "calibration"));
            var audio = new WindowsDesktopAudio(profiles);
            var model = new MainViewModel(audio, profiles, settings, warning);
            var window = new MainWindow { DataContext = model };
            window.RestorePlacement(settings.Window);
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = window;

            var update = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            update.Tick += (_, _) =>
            {
                model.Poll();
                if (window.IsVisible && window.WindowState != WindowState.Minimized)
                {
                    window.SampleMeter();
                    model.SampleLevels();
                }
            };
            var saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            var inventoryTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            IEndpointEvents? idleEvents = null;
            Task save = Task.CompletedTask;
            var quitting = false;
            var closed = false;
            var opened = false;

            void QueueInventory() => Dispatcher.UIThread.Post(() =>
            {
                if (!quitting && !model.Running && !model.Starting)
                {
                    inventoryTimer.Stop();
                    inventoryTimer.Start();
                }
            });
            void OnEndpointChanged(string _, EndpointState __) => QueueInventory();
            void OnEndpointAdded(string _) => QueueInventory();
            void OnDefaultChanged(string? _) => QueueInventory();
            inventoryTimer.Tick += (_, _) =>
            {
                if (model.Loading || model.RefreshOutputsCommand.IsRunning)
                {
                    return;
                }

                inventoryTimer.Stop();
                if (model.RefreshOutputsCommand.CanExecute(null))
                {
                    model.RefreshOutputsCommand.Execute(null);
                }
            };

            async Task SaveAsync()
            {
                var preferences = model.GetSettings(window.GetPlacement());
                try
                {
                    await Task.Run(() => store.Save(preferences));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    model.SettingsWarning = "Sonicast couldn't save your preferences. Check that the Sonicast folder in your local app data is writable.";
                }
            }

            void QueueSave()
            {
                RequestedThemeVariant = model.Appearance switch
                {
                    Appearance.Dark => ThemeVariant.Dark,
                    Appearance.Light => ThemeVariant.Light,
                    _ => ThemeVariant.Default,
                };
                if (!quitting)
                {
                    saveTimer.Stop();
                    saveTimer.Start();
                }
            }

            saveTimer.Tick += (_, _) =>
            {
                if (save.IsCompleted)
                {
                    saveTimer.Stop();
                    save = SaveAsync();
                }
            };
            model.PreferencesChanged += QueueSave;
            QueueSave();
            window.PlacementChanged += QueueSave;
            var tray = TrayIcon.GetIcons(this)![0];
            var trayToggle = tray.Menu!.Items.OfType<NativeMenuItem>().ElementAt(1);
            void UpdatePolling(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName is nameof(model.Starting) or nameof(model.Running) or nameof(model.Stopping))
                {
                    update.IsEnabled = model.Starting || model.Running || model.Stopping;
                }

                if (args.PropertyName is nameof(model.Headline) or nameof(model.StartStopLabel))
                {
                    trayToggle.Header = model.StartStopLabel;
                    tray.ToolTipText = $"Sonicast: {model.Headline}";
                }
            }

            model.PropertyChanged += UpdatePolling;

            void ShowWindow()
            {
                if (!quitting)
                {
                    window.Show();
                    if (window.WindowState == WindowState.Minimized)
                    {
                        window.WindowState = window.GetPlacement().Maximized ? WindowState.Maximized : WindowState.Normal;
                    }

                    window.Activate();
                }
            }

            var activationWait = ThreadPool.RegisterWaitForSingleObject(activation,
                (_, _) => Dispatcher.UIThread.Post(ShowWindow), null, Timeout.Infinite, executeOnlyOnce: false);
            tray.Command = new RelayCommand(ShowWindow);
            tray.Menu.Items.OfType<NativeMenuItem>().First().Command = tray.Command;
            trayToggle.Command = model.TogglePlaybackCommand;
            tray.Menu.Items.OfType<NativeMenuItem>().Last().Command = new AsyncRelayCommand(QuitAsync);

            async Task QuitAsync()
            {
                if (quitting)
                {
                    return;
                }

                quitting = true;
                saveTimer.Stop();
                inventoryTimer.Stop();
                if (idleEvents is not null)
                {
                    idleEvents.EndpointStateChanged -= OnEndpointChanged;
                    idleEvents.EndpointAdded -= OnEndpointAdded;
                    idleEvents.DefaultRenderEndpointChanged -= OnDefaultChanged;
                    idleEvents.Dispose();
                    idleEvents = null;
                }

                try
                {
                    await model.ShutdownAsync();
                    await save;
                    await SaveAsync();
                }
                finally
                {
                    update.Stop();
                    activationWait.Unregister(null);
                    model.PreferencesChanged -= QueueSave;
                    model.PropertyChanged -= UpdatePolling;
                    window.PlacementChanged -= QueueSave;
                    model.Dispose();
                    closed = true;
                    desktop.Shutdown();
                }
            }

            window.Closing += (_, args) =>
            {
                if (closed)
                {
                    return;
                }

                args.Cancel = true;
                if (args.CloseReason == WindowCloseReason.WindowClosing && model.CloseToTray && !quitting)
                {
                    window.Hide();
                }
                else
                {
                    _ = QuitAsync();
                }
            };
            desktop.ShutdownRequested += (_, args) =>
            {
                if (!closed)
                {
                    args.Cancel = true;
                    _ = QuitAsync();
                }
            };
            window.Opened += (_, _) =>
            {
                if (!opened)
                {
                    opened = true;
                    try
                    {
                        idleEvents = audio.WatchEndpoints();
                        idleEvents.EndpointStateChanged += OnEndpointChanged;
                        idleEvents.EndpointAdded += OnEndpointAdded;
                        idleEvents.DefaultRenderEndpointChanged += OnDefaultChanged;
                    }
                    catch (Exception)
                    {
                        model.SettingsWarning = "Sonicast can't watch for device changes on this PC. Restart Sonicast to update the device list.";
                    }

                    model.RefreshCommand.Execute(null);
                }
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
