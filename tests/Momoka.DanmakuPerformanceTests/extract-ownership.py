"""Compile the actual host load method, with only presentation/control boundaries substituted."""
import argparse
import hashlib
from pathlib import Path

parser = argparse.ArgumentParser()
parser.add_argument('--root', type=Path, required=True)
parser.add_argument('--output', type=Path, required=True)
args = parser.parse_args()
source = args.root.resolve() / 'src/Momoka.Shell/ViewModels/PlayerViewModel.Danmaku.cs'
text = source.read_text(encoding='utf-8')
def between(text, start, end):
    if text.count(start) != 1 or text.count(end) != 1:
        raise SystemExit(f'Production danmaku ownership boundaries changed; inspect marker: {start}')
    first = text.index(start)
    last = text.index(end, first + len(start))
    return text[first:last].rstrip()

methods = [
    between(text, '    private bool _danmakuWindowFormBig;', '    private readonly FontLibrary _danmakuFonts;'),
    between(text, '    internal void SetDanmakuWindowForm(', '    private Task<bool> ClearDanmakuAsync()'),
    between(text, '    private int CancelDanmakuSearch()', '    internal void RequestDanmaku()'),
    between(text, '    internal string DanmakuSearchTitle', '    internal DanmakuSettings DanmakuPreferences'),
    between(text, '    private string DefaultDanmakuStatus', '    private void RefreshDanmakuProperties()'),
    between(text, '    private void DanmakuSettingsChanged()', '    private async Task ScheduleDanmakuPushAsync()'),
    between(text, '    private DanmakuSource DefaultSearchSource()', '    private async Task PushDanmakuAsync()'),
    between(text, '    private async Task PushDanmakuAsync()', '    private void DanmakuScriptReady(long serial)'),
    between(text, '    private void DanmakuScriptReady(long serial)', '    internal void ToggleDanmaku()'),
    between(text, '    private void ShowDanmakuMatchFailureNotice(', '\n}'),
]

interaction_source = source.with_name('PlayerViewModel.InputRecovery.cs')
interaction = interaction_source.read_text(encoding='utf-8')
methods += [
    between(interaction, '    internal readonly record struct InteractionContext(', '    internal bool IsCurrentInteraction('),
    between(interaction, '    internal bool IsCurrentPlayback(', '    internal readonly record struct FreezeContext('),
]
output = args.output.resolve()
output.parent.mkdir(parents=True, exist_ok=True)
hashes = '\n'.join('// Production source SHA256: ' + hashlib.sha256(path.read_bytes()).hexdigest()
                   for path in (source, interaction_source))
output.write_text(hashes + '\n#nullable enable\nusing System.Globalization;\nusing Momoka.Configuration;\nusing Momoka.Danmaku;\nusing Momoka.Diagnostics;\nusing Momoka.Emby;\nusing Momoka.Mpv;\nnamespace Momoka.Tests;\n'
                  + 'internal sealed partial class PlayerViewModel\n{\n' + '\n\n'.join(methods) + '\n}\n',
                  encoding='utf-8', newline='\n')
