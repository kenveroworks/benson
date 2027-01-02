using Benson.Core.Audio;
using Benson.Core.Models;
using Benson.Core.Networking;
using Benson.Core.State;
using Wpf = System.Windows;
using WpfControls = System.Windows.Controls;

namespace Benson.Windows.UI;

/// <summary>Voice ID: whether it is on, the recordings it knows the user by, and its shortcut.</summary>
public sealed partial class SettingsWindow
{
    private readonly VoiceIdSetup.Tools? _voiceIdTools;
    private WpfControls.Grid _voiceIdPage = null!;
    private WpfControls.Border _voiceIdCard = null!;
    private VoiceIdSetup? _voiceIdSetup;

    private WpfControls.Grid BuildVoiceId()
    {
        var detail = Words(string.Empty);
        var loading = Words(VoiceIdText.Loading);
        var setUp = Primary(VoiceIdText.SetUp, () => SetUpVoiceId());
        var add = Small(VoiceIdText.AddRecording, () => SetUpVoiceId(adding: true));
        var again = Small(VoiceIdText.SetUpAgain, () => SetUpVoiceId());
        WpfControls.Button delete = null!;
        delete = Small(VoiceIdText.Delete, () =>
        {
            // It can't be undone, so one click by mistake is not enough.
            if ((string)delete.Content == VoiceIdText.DeleteSurely) _appState.DeleteVoiceId();
            else
            {
                delete.Content = VoiceIdText.DeleteSurely;
                FlashLater(3000, () => delete.Content = VoiceIdText.Delete);
            }
        }, isDestructive: true);
        // Some of them are not there at times, so the room between them is at their right.
        var buttons = new WpfControls.StackPanel { Orientation = WpfControls.Orientation.Horizontal };
        foreach (var part in new Wpf.FrameworkElement[] { loading, setUp, add, again, delete })
        {
            part.Margin = new Wpf.Thickness(0, 0, 6, 0);
            buttons.Children.Add(part);
        }
        var shortcut = ShortcutRow(ShortcutUse.VoiceId, VoiceIdText.KeyTitle, string.Empty);
        Follow(() =>
        {
            bool isHere = VoiceIdText.IsSetUpHere(_appState), isLoading = _appState.IsVoiceIdLoading;
            detail.Text = VoiceIdText.Detail(_appState);
            detail.Foreground = _appState.VoiceIdProblem is null ? WpfHelpers.TextSecondaryBrush : WpfHelpers.AccentAmberBrush;
            loading.Visibility = CardKit.Shown(isLoading);
            setUp.Visibility = CardKit.Shown(!isHere && !isLoading);
            add.Visibility = CardKit.Shown(isHere && VoiceIdText.CanAdd(_appState));
            again.Visibility = CardKit.Shown(isHere);
            delete.Visibility = CardKit.Shown(_appState.VoiceId.HasVoice);
            shortcut.Visibility = CardKit.Shown(_appState.VoiceId.IsReady);
        });
        _voiceIdCard = Section(VoiceIdText.Experimental,
            Row(VoiceIdText.Title, detail, Switch(VoiceIdText.Title, () => _appState.IsVoiceIdOn, TurnVoiceId)),
            buttons,
            shortcut,
            Words(VoiceIdText.Limits, 11));
        _voiceIdPage = new WpfControls.Grid { Children = { _voiceIdCard } };
        // Another page, another window in front: what was being recorded is over.
        _voiceIdPage.IsVisibleChanged += (_, _) => { if (!_voiceIdPage.IsVisible) EndVoiceIdSetup(); };
        return _voiceIdPage;
    }

    /// <summary>Without a voice to tell apart the switch would be on and do nothing: the setup comes first, and turns it on at its end.</summary>
    private void TurnVoiceId(bool on)
    {
        if (!on || _appState.VoiceId.IsReady)
        {
            _appState.UseVoiceId = on;
            return;
        }
        ShowVoiceIdPage();
        SyncAllFromState();
        SetUpVoiceId();
    }

    private void ShowVoiceIdPage()
    {
        if (_page != SettingsTab.Features || _feature != SettingsFeature.VoiceId) Go(SettingsTab.Features, SettingsFeature.VoiceId);
    }

    /// <summary>From the menu of Benson's icon: the voice is recorded right away.</summary>
    public void ShowVoiceIdSetup() => RunOnUi(() =>
    {
        if (_disposed || _voiceIdTools is null) return;
        ShowVoiceIdPage();
        ShowWindow();
        if (!_appState.VoiceId.IsReady) SetUpVoiceId();
    });

    /// <summary>The model comes first, when it is not there yet.</summary>
    private async void SetUpVoiceId(bool adding = false)
    {
        if (_voiceIdTools is not { } tools || _voiceIdSetup is not null || !await _appState.GetVoiceIdModelAsync()) return;
        if (_disposed || _voiceIdSetup is not null || !_voiceIdPage.IsVisible) return;
        var setup = _voiceIdSetup = new VoiceIdSetup(WakePhraseChoice.DisplayNameForPreset(_appState.WakeWord), adding, tools);
        _voiceIdCard.Visibility = Wpf.Visibility.Collapsed;
        _voiceIdPage.Children.Add(new VoiceIdRecorder(setup, EndVoiceIdSetup));
        setup.Record();
    }

    private void EndVoiceIdSetup()
    {
        if (_voiceIdSetup is not { } setup) return;
        _voiceIdSetup = null;
        setup.Close();
        if (_voiceIdPage.Children.Count > 1) _voiceIdPage.Children.RemoveAt(1);
        _voiceIdCard.Visibility = Wpf.Visibility.Visible;
        SyncAllFromState();
    }
}
