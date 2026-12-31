"""Check the direct pwsh steps used by Momoka's Windows workflow."""
from __future__ import annotations

import re
from pathlib import Path

WORKFLOW = ".github/workflows/windows-ci.yml"
POWERSHELL = "powershell -NoProfile -ExecutionPolicy Bypass -File tools/"
QUALITY = (
    r"dotnet run --project .\tests\Momoka.Tests\Momoka.Tests.csproj -c Release --no-build --no-restore",
    r"python .\tools\check-main-tree-policy.py --self-test",
    r".\tools\test-remove-worktree.ps1",
    POWERSHELL + "test-maintenance.ps1",
    POWERSHELL + "test-release-maintenance.ps1",
    r".\tools\test-run-regressions.ps1",
    POWERSHELL + "probe-gate.ps1 -Mode selftest",
    *(rf"python .\tools\{script}.py{mode}" for script in ("check-docs", "check-agent-docs")
      for mode in ("", " --self-test")),
)
OFFLINE = (r".\tools\run-regressions.ps1 -All -ExcludeSuite Momoka.SystemNotificationTests "
           r"-Dotnet (Get-Command dotnet).Source -Packages (Join-Path $env:USERPROFILE '.nuget\packages')")
EXIT = "if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }"
FIXTURES = "foreach ($fixture in 'detail-action-readiness-fixture', 'library-resume-paging-fixture') {"
INVOKE = ("$lines = @(dotnet run --project tests/Momoka.Tests/Momoka.Tests.csproj "
          "-c Release --no-build --no-restore -- $fixture $shell $PWD.Path |")
FIXTURE_START = [
    "$manifest = Get-Content tools/regression-suites.json -Raw | ConvertFrom-Json",
    "$shell = (Resolve-Path $manifest.shellAssembly).Path",
    FIXTURES, INVOKE, 'Tee-Object -FilePath "artifacts/regressions/$fixture.log")', EXIT,
]
CHECK_COUNTS = r"if ($lines[-1] -notmatch '^共 ([1-9][0-9]*) 项，通过 \1，失败 0，跳过 0，') { throw "
FIXTURE_RUN = "\n".join(FIXTURE_START + [CHECK_COUNTS + '"$fixture 未完整通过" }', "}"])


def _commands(text: str, job: str) -> set[str]:
    """Only accept unconditional steps, scalar commands or explicit command/exit pairs."""
    match = re.search(rf"(?ms)^  {job}:\n(.*?)(?=^  \S|\Z)", text.partition("\njobs:\n")[2])
    if not match or re.search(r"(?m)^    (if|continue-on-error):", match[1]):
        return set()
    _, _, steps = match[1].partition("\n    steps:\n")
    commands = set()
    for step in re.split(r"(?m)^      - name: [^\n]*\n", steps)[1:]:
        lines = [line for line in step.splitlines() if line.strip() and not line.lstrip().startswith("#")]
        if len(lines) < 2 or lines[0] != "        shell: pwsh" or not lines[1].startswith("        run: "):
            continue
        run = lines[1].removeprefix("        run: ")
        if len(lines) == 2:
            commands.add(run)
        elif run == "|" and all(line.startswith("          ") for line in lines[2:]):
            block = [line.strip() for line in lines[2:]]
            if block[:len(FIXTURE_START)] == FIXTURE_START:
                tail = [line for line in block[len(FIXTURE_START):] if line != "Write-Host $lines[-1]"]
                if len(tail) == 2 and tail[0].startswith(CHECK_COUNTS) and tail[1] == "}":
                    commands.add(FIXTURE_RUN)
            for command, guard in zip(block[::2], block[1::2]):
                if guard != EXIT or not command.startswith((POWERSHELL, "python .\\tools\\")):
                    break
                commands.add(command)
    return commands


def _validate(text: str) -> None:
    for job, required in (("quality", QUALITY), ("offline-regressions", (OFFLINE, FIXTURE_RUN))):
        commands = _commands(text, job)
        for command in required:
            if command not in commands:
                raise ValueError(f"{WORKFLOW} / {job}: 请恢复无条件执行并检查退出码的 pwsh 步骤 {command}")


def validate_ci(root: Path, *, self_test: bool = False) -> int:
    path = root / WORKFLOW
    if not path.is_file():
        raise ValueError(f"请恢复 {WORKFLOW} 及 quality、offline-regressions 作业")
    text = path.read_text(encoding="utf-8-sig")
    _validate(text)
    if not self_test:
        return 0
    mutations = [(command + "\n", "# " + command + "\n") for command in (*QUALITY, OFFLINE, FIXTURES)]
    mutations += [
        ("\njobs:\n", "\n# jobs:\n"),
        ("  quality:\n", "  quality:\n    if: false\n"),
        ("        run: " + QUALITY[2], "        if: false\n        run: " + QUALITY[2]),
        ("        run: " + OFFLINE, "        continue-on-error: true\n        run: " + OFFLINE),
        ("-Mode selftest", "-Mode report"),
        (" -All ", " -List "),
        ("'detail-action-readiness-fixture', ", ""),
        (", 'library-resume-paging-fixture'", ""),
        (INVOKE, "# " + INVOKE),
        (CHECK_COUNTS, "break\n            " + CHECK_COUNTS),
        (CHECK_COUNTS, "# " + CHECK_COUNTS),
        (EXIT, "exit 0"),
    ]
    for old, new in mutations:
        try:
            _validate(text.replace(old, new))
        except ValueError:
            continue
        raise AssertionError(f"{WORKFLOW}: 未拦截失效的 CI 入口 {old!r}")
    return len(mutations)
