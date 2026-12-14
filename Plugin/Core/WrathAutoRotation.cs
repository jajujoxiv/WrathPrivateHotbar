using Dalamud.Plugin;

namespace WrathPrivateHotbar;

// Wrath's Auto-Rotation can send the registered action directly to ActionManager.
// With global replacement suspended, that request would execute the opener.
internal sealed class WrathAutoRotation(IDalamudPluginInterface pi)
{
    private const string PluginName = "WrathPrivateHotbar";
    private enum SetResult { Okay = 0, OkayWorking = 1, Duplicate = 13 }
    private Guid? lease;
    private bool attempted, releasePending;
    private long nextCheck, verifyUntil;

    internal string Status { get; private set; } = "未確認";
    internal string? Notice { get; private set; }

    internal void Check(bool pause, long now)
    {
        if (now < nextCheck) return;
        nextCheck = now + 250;
        try
        {
            if (releasePending || !pause)
            {
                ReleaseLease();
                if (!pause) attempted = false;
            }
            if (!pi.GetIpcSubscriber<bool>("WrathCombo.IPCReady").InvokeFunc())
            {
                Status = "接続待ち";
                Notice = "WrathComboの自動実行を確認中です。離鍵後も技が出る場合は /wrath auto off をお試しください。";
                return;
            }

            var state = pi.GetIpcSubscriber<bool>("WrathCombo.GetAutoRotationState");
            bool enabled = state.InvokeFunc();
            if (enabled && pause && !attempted)
            {
                // Respect a refusal, a user's revocation or a newer controller.
                // Retry only when explicitly re-enabled or on a new Wrath session.
                attempted = true;
                lease = pi.GetIpcSubscriber<string, string, Guid?>("WrathCombo.RegisterForLease")
                    .InvokeFunc(PluginName, PluginName);
                if (lease is { } id)
                {
                    // Dalamud converts the provider's SetResult enum to its integer value.
                    releasePending = true;
                    var result = (SetResult)pi.GetIpcSubscriber<Guid, bool, int>("WrathCombo.SetAutoRotationState")
                        .InvokeFunc(id, false);
                    releasePending = result is not (SetResult.Okay or SetResult.OkayWorking or SetResult.Duplicate);
                    if (releasePending) ReleaseLease();
                    if (result == SetResult.OkayWorking) verifyUntil = now + 1500;
                    enabled = state.InvokeFunc();
                }
            }

            if (enabled)
            {
                if (lease.HasValue && now < verifyUntil)
                {
                    Status = "ON（一時停止の反映待ち）";
                    Notice = "WrathComboの自動実行に一時停止を要求しました。まだONです。";
                    return;
                }
                if (lease != null) ReleaseLease();
                Status = "ON";
                Notice = "WrathComboの自動実行がONです。離鍵後も技が出る場合は /wrath auto off をお試しください。";
                return;
            }

            verifyUntil = 0;
            Status = lease.HasValue ? "OFF（WPHが一時停止中）" : "OFF";
            Notice = lease.HasValue ? "WrathComboの自動実行を一時停止中です。WPHを無効にすると解除します。" : null;
        }
        catch (Exception)
        {
            Status = "確認できません";
            Notice = "WrathComboの自動実行を確認できません。離鍵後も技が出る場合は /wrath auto off をお試しください。";
            nextCheck = now + 3000;
        }
    }

    private void ReleaseLease()
    {
        if (lease is not { } id) return;
        releasePending = true;
        pi.GetIpcSubscriber<Guid, object>("WrathCombo.ReleaseControl").InvokeAction(id);
        lease = null;
        verifyUntil = 0;
        releasePending = false;
    }

    internal void Reset()
    {
        nextCheck = 0;
        attempted = false;
        Status = "未確認";
        Notice = null;
        try { ReleaseLease(); }
        catch (Exception)
        {
            // A provider that has already shut down revokes its own leases.
            Status = "一時停止の解除を確認できません";
            Notice = "自動実行の状態を /wrath autosettings で確認してください。";
        }
    }
}
