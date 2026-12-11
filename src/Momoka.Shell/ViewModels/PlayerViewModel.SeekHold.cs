using Microsoft.UI.Xaml;
using Momoka.Diagnostics;
using Momoka.Playback;
using Momoka.Shell.Interop;

namespace Momoka.Shell.ViewModels;

/// <summary>
/// 长按 ← / →（2026-11-24 用户令「在快退和快进下方新增，快进跨度（倍），长按箭头以这个倍速播放」；
/// 2026-12-11 用户令「长按快退用不了，应该是倍速倒放才对」）。
/// <para>
/// 单击跳一次秒数；按住约半秒后 → 倍速正放、← 倍速倒放，松手都回到按下之前的速度。倒放走 mpv 的
/// <c>play-direction=backward</c>；内核不接受这个选项时，← 退回原来的连续快退（每 200ms 按倍率往回
/// 跳一步）。暂停时也用连续快退：倒放要推进播放时钟，暂停着按下去不会看到画面往回走。
/// </para>
/// <para>
/// 倒放和硬件解码一起用可能耗尽显存并崩溃（mpv 手册的已知问题），所以倒放期间先把 <c>hwdec</c> 让成
/// <c>no</c>，松手恢复。所有写入都带起按时的文件代次，换片后迟到的收尾不会写到下一集。
/// </para>
/// <para>
/// 集成模式用 WinUI 的 KeyDown／KeyUp，内置独占模式用 mpv 转发的按下／松开消息。仍轮询
/// <see cref="Native.KeyDown(int)"/>，处理焦点变化等导致的松开事件丢失。
/// </para>
/// <para>
/// 自动重复的消息在待判定期与长按中都直接吞掉：它们只在证明「键还按着」，而这件事已经由轮询回答，
/// 再让每一条重复都跳一次秒数，就退回用户要改掉的那个「按住一路狂跳」。
/// </para>
/// </summary>
public sealed partial class PlayerViewModel
{
    private DispatcherTimer? _seekHoldPoll;
    private string? _seekHoldPending;   // 按下了，还没到长按判定时间
    private string? _seekHoldActive;    // 已经在长按：→ 倍速 / ← 倒放（或退回连续快退）
    private int _seekHoldKey;           // 这一按对应的物理键，问 GetAsyncKeyState 用
    private long _seekHoldPressedAt;
    private long _seekHoldNextRewind;
    private double _seekHoldPreviousSpeed = 1;
    private int _seekHoldSequence;      // 每次开始／结束长按都递增，异步准备的倒放据此作废
    private FreezeContext _seekHoldFreeze;
    private string? _seekHoldDirectionOption;  // 内核认下的方向选项名（play-direction / play-dir）
    private bool _seekHoldReverseUnsupported;  // 本场播放已经确认内核不认倒放，后续长按直接走连续快退
    private bool _seekHoldReversing;           // ← 已经切到倒放（不是退回的连续快退）
    private string? _seekHoldHardwareDecoder;  // 倒放期间让出的硬解选项值，松手恢复
    private Task _seekHoldBegin = Task.CompletedTask;    // 正在准备倒放的异步任务，换片前要等它收尾
    private Task _seekHoldRestore = Task.CompletedTask;  // 上一场倒放的方向／硬解还原任务

    /// <summary>
    /// 换片前调用：收掉长按、清掉「本场内核不支持倒放」的记忆，并把上一场倒放的方向与硬解还原任务交给
    /// 调用方等待。放在这里而不是让 <c>PlayerViewModel.Transport.cs</c> 直接摸字段，是因为自然接续夹具只
    /// 编译 Transport 与相关 partial，用一个入口替代散落的字段引用。
    /// <para>
    /// 还要等正在准备的倒放：它可能已经把方向切成 backward、还没走到松手清理；换片必须排在它的收尾之后，
    /// 否则收尾命令会带着旧文件代次被丢掉，下一集就会反向起播。
    /// </para>
    /// </summary>
    internal async Task ResetSeekHoldForPlaybackAsync()
    {
        CancelSeekHold();
        _seekHoldReverseUnsupported = false;
        await _seekHoldBegin.ConfigureAwait(true);
        await _seekHoldRestore.ConfigureAwait(true);
    }

    /// <summary>
    /// 每次独立按下快退／快进都跳一次秒数并开始等长按。集成模式的系统自动重复交给轮询。
    /// </summary>
    internal void NoteSeekKeyPress(string action, int keyCode, bool repeated = false)
    {
        if (!SeekHold.IsSeek(action)) return;

        // 拿不到可轮询的物理键码时，按一下跳一次。
        if (keyCode == 0 || !_playback.IsPlaying)
        {
            if (action == SeekHold.Forward) SeekForward();
            else SeekBackward();
            return;
        }

        if (_seekHoldActive == action)
        {
            // 同一个动作在长按中又来了一条：自动重复吞掉；WasKeyDown=false 说明上一按的 KeyUp 漏了，
            // 这一下是新按下 —— 先收掉旧长按，再照第一次按下那样跳一次并重新等判定。
            if (repeated) return;
            EndSeekHold();
        }
        else if (_seekHoldPending == action)
        {
            // 同一条键的自动重复：跳秒已经发生过一次，这里只让它继续等长按判定。
            if (repeated) return;
            // 这是新的一次按下，上一按可能未收到松开事件。
            ClearSeekHoldPending();
        }
        else if (_seekHoldPending is not null || _seekHoldActive is not null)
        {
            // 换了一颗方向键／换了一个方向：先把上一按的倍速／快退收掉。
            EndSeekHold();
        }

        if (action == SeekHold.Forward) SeekForward();
        else SeekBackward();
        _seekHoldPending = action;
        _seekHoldKey = keyCode;
        _seekHoldPressedAt = Now;
        SeekHoldPoll.Start();
    }

    /// <summary>集成模式的 KeyUp：松开就结束长按。</summary>
    internal void ReleaseSeekKey(int keyCode)
    {
        if (keyCode == 0 || keyCode != _seekHoldKey) return;
        if (_seekHoldActive is not null) EndSeekHold();
        else ClearSeekHoldPending();
    }

    /// <summary>
    /// 别的快捷键按下、停止播放、换片、页面退出时调用：长按中的 → 先还原速度，长按中的 ← 先还原方向与
    /// 硬解，待判定的只清状态（它本来也只跳过一次秒）。
    /// </summary>
    internal void CancelSeekHold()
    {
        if (_seekHoldActive is not null) EndSeekHold();
        else ClearSeekHoldPending();
    }

    private void PressNativeSeekKey(string action)
    {
        if (!HeadlessPlayback || !_playback.CanControl) return;
        var stroke = ShortcutCatalog.Resolve(ShortcutBindings).GetValueOrDefault(action);
        NoteSeekKeyPress(action, stroke is { IsEmpty: false } ? ShortcutKeyCatalog.KeyCode(stroke.Key) : 0);
    }

    private void ReleaseNativeSeekKey(string action)
    {
        if (HeadlessPlayback && (_seekHoldActive == action || _seekHoldPending == action)) CancelSeekHold();
    }

    private DispatcherTimer SeekHoldPoll => _seekHoldPoll ??= CreateSeekHoldPoll();

    private DispatcherTimer CreateSeekHoldPoll()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(SeekHold.PollMilliseconds) };
        timer.Tick += (_, _) => OnSeekHoldPoll();
        return timer;
    }

    private void OnSeekHoldPoll()
    {
        if (_seekHoldPending is { } pending)
        {
            if (!Native.KeyDown(_seekHoldKey))
            {
                ClearSeekHoldPending();
                return;
            }
            if (!SeekHold.IsHeld(_seekHoldPressedAt, Now)) return;
            BeginSeekHold(pending);
        }

        if (_seekHoldActive is not { } active) return;

        if (!Native.KeyDown(_seekHoldKey))
        {
            EndSeekHold();
            return;
        }

        // → 已经在倍速正放，← 已经把方向交给内核：两者都不再每拍发命令。
        if (active != SeekHold.Backward || _seekHoldReversing || Now < _seekHoldNextRewind) return;
        _seekHoldNextRewind = Now + SeekHold.RewindStepMilliseconds;
        SeekBy(-SeekHold.RewindStepSeconds(Settings.Playback.SeekBackwardHoldMultiplier));
    }

    private void BeginSeekHold(string action)
    {
        _seekHoldPending = null;
        _seekHoldActive = action;
        _seekHoldPreviousSpeed = SpeedValue;
        var sequence = ++_seekHoldSequence;

        if (action == SeekHold.Forward)
        {
            // 松手回到按下之前的速度，不是回到 1×：用户可能正停在 1.5×，按住 → 只是临时快进。
            SetSpeed(Settings.Playback.SeekForwardHoldMultiplier);
            return;
        }

        // 暂停着倒放不会动（倒放推进的是播放时钟）；保留连续快退，能一帧一帧往回看。
        // 本场已经确认内核不认倒放时也不再重试，免得每次长按都让硬解白切两回。
        if (Status.Paused || _seekHoldReverseUnsupported)
        {
            _seekHoldNextRewind = Now + SeekHold.RewindStepMilliseconds;
            return;
        }

        // 倒放准备期间先别让连续快退插进来；准备失败再放开（见 BeginReverseHoldAsync）。
        _seekHoldNextRewind = long.MaxValue;
        _seekHoldFreeze = CaptureFreeze();
        _seekHoldBegin = BeginReverseHoldAsync(sequence, _seekHoldFreeze);
    }

    /// <summary>
    /// ← 的长按：先让出硬解，再把播放方向切到 backward。内核不接受方向选项时退回连续快退；
    /// 等待期间已经松手的话，把改过的两项原样收回。所有命令都带起按时的文件代次，迟到不会写到下一集。
    /// </summary>
    private async Task BeginReverseHoldAsync(int sequence, FreezeContext freeze)
    {
        var multiplier = Settings.Playback.SeekBackwardHoldMultiplier;

        // 读不到当前实现就当没设过，不碰 —— 没有可还原的值时宁可承受内核自己的倒放限制。
        var hardware = await _playback.GetTextAsync("hwdec").ConfigureAwait(true);
        var suspended = false;
        if (hardware is { Length: > 0 } and not "no")
        {
            suspended = await CommandAsync(freeze, "set", "hwdec", "no").ConfigureAwait(true);
            // 硬解让不出来就不进倒放：mpv 手册明确二者同用可能耗尽显存。退回连续快退，本场不再重试。
            if (!suspended)
            {
                if (Stale()) return;
                _seekHoldReverseUnsupported = true;
                Log.Warn(Category, "硬解无法在倒放期间让出，长按快退退回连续快退");
                _seekHoldNextRewind = Now + SeekHold.RewindStepMilliseconds;
                return;
            }
        }

        if (Stale())
        {
            await RestoreHardwareAsync(freeze, suspended, hardware).ConfigureAwait(true);
            return;
        }

        if (!await TrySetPlayDirectionAsync(freeze, SeekHold.PlayDirectionBackward).ConfigureAwait(true))
        {
            await RestoreHardwareAsync(freeze, suspended, hardware).ConfigureAwait(true);
            if (Stale()) return;
            _seekHoldReverseUnsupported = true;
            Log.Info(Category, "内核不接受倒放选项，长按快退退回连续快退");
            _seekHoldNextRewind = Now + SeekHold.RewindStepMilliseconds;
            return;
        }

        if (Stale())
        {
            await RestoreDirectionAsync(freeze, SeekHold.PlayDirectionForward).ConfigureAwait(true);
            await RestoreHardwareAsync(freeze, suspended, hardware).ConfigureAwait(true);
            return;
        }

        _seekHoldReversing = true;
        _seekHoldHardwareDecoder = suspended ? hardware : null;
        SetSpeed(multiplier, notice: false);
        _ = _playback.CommandForActiveFileAsync(
            freeze.Generation, freeze.FileGeneration, "show-text", $"倒放：{multiplier}×", "1200");

        bool Stale() => sequence != _seekHoldSequence || _seekHoldActive != SeekHold.Backward;
    }

    /// <summary>内核认哪条方向选项就用哪条；先前认过的那条失败时清掉缓存，两条都再试一次。</summary>
    private async Task<bool> TrySetPlayDirectionAsync(FreezeContext freeze, string direction)
    {
        var known = _seekHoldDirectionOption;
        if (known is not null && await CommandAsync(freeze, "set", known, direction).ConfigureAwait(true))
            return true;

        foreach (var name in SeekHold.PlayDirectionOptions)
        {
            if (string.Equals(name, known, StringComparison.Ordinal)) continue;
            if (await CommandAsync(freeze, "set", name, direction).ConfigureAwait(true))
            {
                _seekHoldDirectionOption = name;
                return true;
            }
        }

        _seekHoldDirectionOption = null;
        return false;
    }

    private async Task RestoreDirectionAsync(FreezeContext freeze, string direction)
    {
        if (_seekHoldDirectionOption is not { } option) return;
        await CommandAsync(freeze, "set", option, direction).ConfigureAwait(true);
    }

    private Task RestoreHardwareAsync(FreezeContext freeze, bool suspended, string? hardware) =>
        suspended && hardware is { Length: > 0 }
            ? CommandAsync(freeze, "set", "hwdec", hardware)
            : Task.CompletedTask;

    private Task<bool> CommandAsync(FreezeContext freeze, params string[] arguments) =>
        _playback.CommandForActiveFileAsync(freeze.Generation, freeze.FileGeneration, arguments);

    private void EndSeekHold()
    {
        var active = _seekHoldActive;
        _seekHoldActive = null;
        _seekHoldPending = null;
        _seekHoldKey = 0;
        _seekHoldNextRewind = 0;
        _seekHoldSequence++;
        _seekHoldPoll?.Stop();

        if (active == SeekHold.Forward)
        {
            SetSpeed(_seekHoldPreviousSpeed, notice: false);
        }
        else if (active == SeekHold.Backward && _seekHoldReversing)
        {
            _seekHoldReversing = false;
            SetSpeed(_seekHoldPreviousSpeed, notice: false);
            _seekHoldRestore = RestoreAfterReverseAsync(_seekHoldFreeze, _seekHoldHardwareDecoder);
            _seekHoldHardwareDecoder = null;
        }
    }

    /// <summary>方向先回 forward，再还原硬解。换片前 <c>StartPlaybackAsync</c> 会等这一条落地。</summary>
    private async Task RestoreAfterReverseAsync(FreezeContext freeze, string? hardware)
    {
        await RestoreDirectionAsync(freeze, SeekHold.PlayDirectionForward).ConfigureAwait(true);
        await RestoreHardwareAsync(freeze, hardware is { Length: > 0 }, hardware).ConfigureAwait(true);
    }

    private void ClearSeekHoldPending()
    {
        _seekHoldPending = null;
        _seekHoldKey = 0;
        if (_seekHoldActive is null) _seekHoldPoll?.Stop();
    }
}
