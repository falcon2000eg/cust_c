using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Threading.Tasks;
using System.Windows;

namespace CustomerIssuesManager.Controls;

public partial class CaseTechnicalDetailsPanel : System.Windows.Controls.UserControl
{
    private bool _isInitialized;

    public event EventHandler? TechnicalDetailsChanged;

    public CaseTechnicalDetailsPanel()
    {
        var inheritedResources = StaTestResourceContext.Current;
        if (inheritedResources != null)
        {
            Resources.MergedDictionaries.Add(inheritedResources);
        }

        using (StaTestResourceContext.Push(inheritedResources))
        {
            InitializeComponent();
        }

        WireSubPanels();
    }

    internal CaseTechnicalDetailsPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        using (StaTestResourceContext.Push(resources))
        {
            InitializeComponent();
        }

        WireSubPanels();
    }

    public bool HasUnsavedChanges =>
        MeterFaultsPanel.HasUnsavedChanges ||
        ReadingErrorPanel.HasUnsavedChanges ||
        TamperingPanel.HasUnsavedChanges ||
        SubscriberTransferPanel.HasUnsavedChanges;

    private void WireSubPanels()
    {
        MeterFaultsPanel.FaultsChanged += (_, _) => TechnicalDetailsChanged?.Invoke(this, EventArgs.Empty);
        ReadingErrorPanel.ReadingErrorChanged += (_, _) => TechnicalDetailsChanged?.Invoke(this, EventArgs.Empty);
        TamperingPanel.TamperingChanged += (_, _) => TechnicalDetailsChanged?.Invoke(this, EventArgs.Empty);
        SubscriberTransferPanel.TransferChanged += (_, _) => TechnicalDetailsChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Initialize(
        ICaseMeterFaultService? meterFaultService,
        ICaseTechnicalDetailsService? technicalDetailsService,
        ILookupManagementService? lookupManagementService = null,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        MeterFaultsPanel.Initialize(meterFaultService, lookupManagementService, currentUserSession, timeProvider);
        ReadingErrorPanel.Initialize(technicalDetailsService, currentUserSession, timeProvider);
        TamperingPanel.Initialize(technicalDetailsService, lookupManagementService, currentUserSession, timeProvider);
        SubscriberTransferPanel.Initialize(technicalDetailsService, currentUserSession, timeProvider);
        _isInitialized = true;
    }

    public void ClearState(string emptyTitle, string emptyHint)
    {
        EmptyStateTitleTextBlock.Text = emptyTitle;
        EmptyStateHintTextBlock.Text = emptyHint;
        UnsavedCaseOverlay.Visibility = Visibility.Visible;
        TechnicalSubTabControl.IsEnabled = false;

        MeterFaultsPanel.ClearState(emptyTitle, emptyHint);
        ReadingErrorPanel.ClearState();
        TamperingPanel.ClearState();
        SubscriberTransferPanel.ClearState();
    }

    public async Task LoadForCaseAsync(Case? selectedCase)
    {
        if (selectedCase == null || selectedCase.Id <= 0)
        {
            ClearState(
                "احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل",
                "يمكنك تسجيل أعطال العداد وأخطاء القراءة والعبث ونقل رقم المشترك فور حفظ الشكوى.");
            return;
        }

        UnsavedCaseOverlay.Visibility = Visibility.Collapsed;
        TechnicalSubTabControl.IsEnabled = _isInitialized;

        await Task.WhenAll(
            MeterFaultsPanel.LoadForCaseAsync(selectedCase),
            ReadingErrorPanel.LoadForCaseAsync(selectedCase),
            TamperingPanel.LoadForCaseAsync(selectedCase),
            SubscriberTransferPanel.LoadForCaseAsync(selectedCase));
    }

    public async Task RefreshLookupsAsync()
    {
        await Task.WhenAll(
            MeterFaultsPanel.RefreshLookupsAsync(),
            TamperingPanel.RefreshLookupsAsync());
    }

    public async Task<bool> TrySavePendingChangesAsync()
    {
        if (MeterFaultsPanel.HasUnsavedChanges)
        {
            if (!await MeterFaultsPanel.TrySavePendingChangesAsync())
            {
                TechnicalSubTabControl.SelectedItem = MeterFaultsSubTabItem;
                return false;
            }
        }

        if (ReadingErrorPanel.HasUnsavedChanges)
        {
            if (!await ReadingErrorPanel.TrySaveAsync())
            {
                TechnicalSubTabControl.SelectedItem = ReadingErrorSubTabItem;
                return false;
            }
        }

        if (TamperingPanel.HasUnsavedChanges)
        {
            if (!await TamperingPanel.TrySaveAsync())
            {
                TechnicalSubTabControl.SelectedItem = TamperingSubTabItem;
                return false;
            }
        }

        if (SubscriberTransferPanel.HasUnsavedChanges)
        {
            if (!await SubscriberTransferPanel.TrySaveAsync())
            {
                TechnicalSubTabControl.SelectedItem = SubscriberTransferSubTabItem;
                return false;
            }
        }

        return true;
    }

    public void DiscardUnsavedChanges()
    {
        MeterFaultsPanel.DiscardUnsavedChanges();
        ReadingErrorPanel.DiscardUnsavedChanges();
        TamperingPanel.DiscardUnsavedChanges();
        SubscriberTransferPanel.DiscardUnsavedChanges();
    }
}
