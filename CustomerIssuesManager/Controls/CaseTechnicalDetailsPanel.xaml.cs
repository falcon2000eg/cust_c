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
        MeterFaultsPanel.HasUnsavedChanges || ReadingErrorPanel.HasUnsavedChanges;

    private void WireSubPanels()
    {
        MeterFaultsPanel.FaultsChanged += (_, _) => TechnicalDetailsChanged?.Invoke(this, EventArgs.Empty);
        ReadingErrorPanel.ReadingErrorChanged += (_, _) => TechnicalDetailsChanged?.Invoke(this, EventArgs.Empty);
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
    }

    public async Task LoadForCaseAsync(Case? selectedCase)
    {
        if (selectedCase == null || selectedCase.Id <= 0)
        {
            ClearState(
                "احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل",
                "يمكنك تسجيل أعطال العداد وأخطاء القراءة فور حفظ الشكوى.");
            return;
        }

        UnsavedCaseOverlay.Visibility = Visibility.Collapsed;
        TechnicalSubTabControl.IsEnabled = _isInitialized;

        await Task.WhenAll(
            MeterFaultsPanel.LoadForCaseAsync(selectedCase),
            ReadingErrorPanel.LoadForCaseAsync(selectedCase));
    }

    public async Task RefreshLookupsAsync()
    {
        await MeterFaultsPanel.RefreshLookupsAsync();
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

        return true;
    }

    public void DiscardUnsavedChanges()
    {
        MeterFaultsPanel.DiscardUnsavedChanges();
        ReadingErrorPanel.DiscardUnsavedChanges();
    }
}
