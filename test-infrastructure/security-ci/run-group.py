"""Runs one part of the integration tests: run-group.py <number> <count> [--canonical]

Every class belongs to exactly one part. A class counts by its number of tests, so the parts are about equally large.
"""
import re
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
TESTS = ROOT / 'Tests/TaskRite.Api.IntegrationTests'
CLASS = re.compile(r'^\s*public (?:sealed |partial )*class (\w+)', re.M)
TEST = re.compile(r'\[(?:Fact|Theory|InlineData)\b')


def test_classes():
    counts = {}
    for path in sorted(TESTS.rglob('*.cs')):
        if {'bin', 'obj'} & set(path.relative_to(TESTS).parts):
            continue
        text = path.read_text(encoding='utf-8-sig')
        found = list(CLASS.finditer(text))
        for index, match in enumerate(found):
            end = found[index + 1].start() if index + 1 < len(found) else len(text)
            tests = len(TEST.findall(text, match.end(), end))
            if tests:
                counts[match[1]] = counts.get(match[1], 0) + tests
    return counts


def part(number, count):
    parts = [[0, []] for _ in range(count)]
    for name, tests in sorted(test_classes().items(), key=lambda item: (-item[1], item[0])):
        smallest = min(parts, key=lambda candidate: candidate[0])
        smallest[0] += tests
        smallest[1].append(name)
    return parts[number - 1][1]


def main():
    options = [argument for argument in sys.argv[1:] if argument.startswith('--')]
    numbers = [int(argument) for argument in sys.argv[1:] if not argument.startswith('--')]
    if len(numbers) != 2 or not 1 <= numbers[0] <= numbers[1] or set(options) - {'--canonical'}:
        sys.exit(__doc__)
    command = [sys.executable, str(Path(__file__).with_name('run.py')), '--integration-only', *options]
    for name in part(*numbers):
        command += ['--integration-class', 'TaskRite.Api.IntegrationTests.' + name]
    sys.exit(subprocess.run(command, cwd=ROOT).returncode)


if __name__ == '__main__':
    main()
