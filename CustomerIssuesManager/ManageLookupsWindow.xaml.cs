using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class ManageLookupsWindow : Window
{
    private readonly ILookupManagementService _lookupManagementService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly NotificationService _notificationService;
    private readonly Dictionary<LookupEntityKind, LookupListEditorControl> _editors = new();
    private readonly HashSet<LookupEntityKind> _loadedKinds = new();
    private bool _isUiReady;
    private bool _isClosingDueToDemotion;

    public bool HasChanges { get; private set; }

    public ManageLookupsWindow(
        ILookupManagementService lookupManagementService,
        ICurrentUserSession currentUserSession)
        : this(lookupManagementService, currentUserSession, preloadedResources: null)
    {
    }

    internal ManageLookupsWindow(
        ILookupManagementService lookupManagementService,
        ICurrentUserSession currentUserSession,
        ResourceDictionary? preloadedResources)
    {
        if (preloadedResources != null)
        {
            Resources.MergedDictionaries.Add(preloadedResources);
        }

        _lookupManagementService = lookupManagementService ?? throw new ArgumentNullException(nameof(lookupManagementService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));

        using (StaTestResourceContext.Push(preloadedResources))
        {
            InitializeComponent();
        }
        _notificationService = new NotificationService(this);

        RegisterEditor(LookupEntityKind.BusinessActivity, BusinessActivitiesEditor);
        RegisterEditor(LookupEntityKind.MeterCode, MeterCodesEditor);
        RegisterEditor(LookupEntityKind.MeterFaultType, MeterFaultTypesEditor);
        RegisterEditor(LookupEntityKind.TamperingType, TamperingTypesEditor);

        _isUiReady = true;

        _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += ManageLookupsWindow_Loaded;
        Closed += ManageLookupsWindow_Closed;
        PreviewKeyDown += ManageLookupsWindow_PreviewKeyDown;
    }

    private void RegisterEditor(LookupEntityKind kind, LookupListEditorControl editor)
    {
        editor.Initialize(kind, _lookupManagementService, _currentUserSession, _notificationService);
        editor.DataChanged += (_, _) => HasChanges = true;
        _editors[kind] = editor;
    }

    private void ManageLookupsWindow_Closed(object? sender, EventArgs e)
    {
        _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
    }

    private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
    {
        if (_currentUserSession.IsAdmin)
        {
            return;
        }

        void CloseOnDemotion()
        {
            if (_isClosingDueToDemotion || !IsLoaded)
            {
                return;
            }

            if (_isLoadingTab)
            {
                _pendingDemotionClose = true;
                return;
            }

            _isClosingDueToDemotion = true;
            Close();
        }

        if (Dispatcher.CheckAccess())
        {
            CloseOnDemotion();
        }
        else
        {
            Dispatcher.BeginInvoke((Action)CloseOnDemotion);
        }
    }

    private async void ManageLookupsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(
                CurrentUserSession.AdminOnlyErrorMessage,
                "صلاحيات غير كافية",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Close();
            return;
        }

        WindowBoundsHelper.ClampToWorkArea(this);
        await EnsureTabLoadedAsync(GetSelectedLookupKind(), forceReload: true);
    }

    private async void LookupsTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || !IsLoaded || !ReferenceEquals(e.OriginalSource, LookupsTabControl))
        {
            return;
        }

        if (!_currentUserSession.IsAdmin)
        {
            return;
        }

        await EnsureTabLoadedAsync(GetSelectedLookupKind(), forceReload: false);
    }

    private bool _isLoadingTab;
    private bool _pendingDemotionClose;

    private async Task EnsureTabLoadedAsync(LookupEntityKind kind, bool forceReload)
    {
        if (!forceReload && _loadedKinds.Contains(kind))
        {
            return;
        }

        if (_editors.TryGetValue(kind, out var editor))
        {
            _isLoadingTab = true;
            try
            {
                await editor.LoadItemsAsync();
                _loadedKinds.Add(kind);
            }
            finally
            {
                _isLoadingTab = false;
                if (_pendingDemotionClose && !_currentUserSession.IsAdmin && !_isClosingDueToDemotion && IsLoaded)
                {
                    _isClosingDueToDemotion = true;
                    Close();
                }
            }
        }
    }

    private LookupEntityKind GetSelectedLookupKind()
    {
        if (LookupsTabControl?.SelectedItem == MeterCodesTabItem)
        {
            return LookupEntityKind.MeterCode;
        }

        if (LookupsTabControl?.SelectedItem == MeterFaultTypesTabItem)
        {
            return LookupEntityKind.MeterFaultType;
        }

        if (LookupsTabControl?.SelectedItem == TamperingTypesTabItem)
        {
            return LookupEntityKind.TamperingType;
        }

        return LookupEntityKind.BusinessActivity;
    }

    private void ManageLookupsWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            var currentKind = GetSelectedLookupKind();
            if (_editors.TryGetValue(currentKind, out var editor) && editor.IsFormOpen)
            {
                editor.CloseInlineForm();
                e.Handled = true;
                return;
            }

            e.Handled = true;
            Close();
        }
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        _loadedKinds.Clear();
        await EnsureTabLoadedAsync(GetSelectedLookupKind(), forceReload: true);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            try
            {
                DialogResult = HasChanges;
                return;
            }
            catch (InvalidOperationException)
            {
                // Fall back to Close() if shown non-modally
            }
        }

        Close();
    }
}
