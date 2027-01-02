using Benson.Core.Abstractions;
using Benson.Core.Audio;
using Benson.Core.Models;

namespace Benson.Core.State;

/// <summary>Voice ID: whether it is on, and the voice it was set up with (<see cref="Audio.VoiceId"/>).</summary>
public sealed partial class AppState
{
    private readonly object _voiceIdLock = new();
    private VoiceId? _voiceId;
    private bool _isVoiceIdLoading;

    public VoiceId VoiceId
    {
        get
        {
            lock (_voiceIdLock)
            {
                if (_voiceId is { } made) return made;
                // Beside the settings, so that a test never reads or writes the user's own voice.
                string file = _settingsPath is null ? BensonPaths.VoiceIdFilePath : Path.Combine(Path.GetDirectoryName(_settingsPath) ?? ".", Path.GetFileName(BensonPaths.VoiceIdFilePath));
                var voice = _voiceId = new VoiceId(file);
                voice.Changed += VoiceIdChanged;
                return voice;
            }
        }
    }

    /// <summary>The switch. Without a voice that was set up it does nothing (<see cref="IsVoiceIdOn"/>).</summary>
    public bool UseVoiceId
    {
        get => _settings.UseVoiceId;
        set
        {
            if (_settings.UseVoiceId == value) return;
            _settings.UseVoiceId = value;
            Persist();
            OnPropertyChanged();
        }
    }

    public bool IsVoiceIdOn => UseVoiceId && VoiceId.IsReady;

    /// <summary>A voice was set up or deleted, or the model for it came. The shortcut comes and goes with that.</summary>
    public void VoiceIdChanged()
    {
        OnPropertyChanged(nameof(VoiceId));
        OnPropertyChanged(nameof(VoiceIdKeys));
    }

    /// <summary>The model for it is on its way.</summary>
    public bool IsVoiceIdLoading { get => _isVoiceIdLoading; private set => SetField(ref _isVoiceIdLoading, value); }

    /// <summary>Why it could not be set up. Null when there is nothing to say.</summary>
    public string? VoiceIdProblem { get; private set; }

    /// <summary>The model comes with the voice pack. Where it is missing, or is not in memory yet, this brings it.</summary>
    public async Task<bool> GetVoiceIdModelAsync()
    {
        if (VoiceId.Model is not { } model) return false;
        if (model.IsReady) return true;
        if (IsVoiceIdLoading) return false;
        ShowVoiceIdProblem(null);
        IsVoiceIdLoading = true;
        bool isThere = false;
        try { isThere = await model.DownloadAndLoadAsync(new Progress<string>(AppendLog)).ConfigureAwait(false); }
        catch (Exception ex) { AppendLog($"Voice ID model: {ex.Message}"); }
        if (!isThere) ShowVoiceIdProblem(VoiceIdText.NoModel);
        IsVoiceIdLoading = false;
        VoiceIdChanged();
        return isThere;
    }

    private void ShowVoiceIdProblem(string? problem)
    {
        if (VoiceIdProblem == problem) return;
        VoiceIdProblem = problem;
        OnPropertyChanged(nameof(VoiceIdProblem));
    }

    /// <summary>The key, and the row in the menu. Only once there is a voice to tell apart.</summary>
    public void ToggleVoiceId()
    {
        if (!VoiceId.IsReady) return;
        UseVoiceId = !UseVoiceId;
        ShowBarNote(UseVoiceId ? VoiceIdText.NowOn : VoiceIdText.NowOff, 2);
    }

    /// <summary>The voice is gone for good, and the switch is off.</summary>
    public void DeleteVoiceId()
    {
        UseVoiceId = false;
        ShowVoiceIdProblem(null);
        VoiceId.Delete();
    }

    /// <summary>This key came last, so the usual one may be the user's choice for something else, and stays that.</summary>
    public KeyCombo? VoiceIdKeys
    {
        get
        {
            var keys = KeyCombo.Saved(_settings.VoiceIdHotkey, ShortcutUse.VoiceId);
            return _settings.VoiceIdHotkey is null && (keys == TalkKeys || keys == StopKeys || keys == OnOffKeys || keys == MuteKeys || keys == NotesKeys) ? null : keys;
        }
        set
        {
            if (VoiceIdKeys == value) return;
            _settings.VoiceIdHotkey = value?.Text ?? KeyCombo.None;
            Persist();
            OnPropertyChanged();
        }
    }
}
