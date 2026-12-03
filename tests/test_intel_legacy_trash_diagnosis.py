import re
import runpy
import tempfile
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
DIAG = runpy.run_path(str(ROOT / 'scripts/run-intel-legacy-trash-diagnosis.py'))
NS = '{http://microsoft.com/schemas/VisualStudio/TeamTest/2010}'


def fixture(deferred=False):
    root = ET.Element(NS + 'TestRun')
    definitions = ET.SubElement(root, NS + 'TestDefinitions')
    results = ET.SubElement(root, NS + 'Results')
    for index, (name, method) in enumerate(DIAG['EXPECTED'].items()):
        identity = method if deferred else f'case-{index}'
        if not any(node.get('id') == identity for node in definitions):
            unit = ET.SubElement(definitions, NS + 'UnitTest', id=identity)
            ET.SubElement(unit, NS + 'TestMethod', className=DIAG['TEST_CLASS'], name=method)
        ET.SubElement(results, NS + 'UnitTestResult', testName=name, testId=identity,
                      executionId=f'exec-{index}', outcome='Passed')
    summary = ET.SubElement(root, NS + 'ResultSummary', outcome='Completed')
    ET.SubElement(summary, NS + 'Counters', total='9', executed='9', passed='9', failed='0', notExecuted='0')
    return root, results


class IntelLegacyTrashTests(unittest.TestCase):
    def test_exact_parent_filter_and_crash_rows_match_source(self):
        source = (ROOT / 'tests/MeowChan.Tests/Storage/LegacyTrashPosixTests.cs').read_text()
        facts = re.findall(r'\[LegacyTrashPosixFact\]\s+public void (\w+)', source)
        theory, = re.findall(r'\[LegacyTrashPosixCrashTheory\](?:\s+\[InlineData\(\w+\)\])+\s+'
                             r'public async Task (\w+)', source)
        self.assertEqual(len(facts), 6)
        self.assertEqual(DIAG['PARENT_FILTER'].split('|'),
                         [f'FullyQualifiedName={DIAG["TEST_CLASS"]}.{method}' for method in [*facts, theory]])
        constants = dict(re.findall(r'private const string (\w+) = "([^"]+)";', source))
        checkpoints = [constants[key] for key in re.findall(r'\[InlineData\((\w+)\)\]', source)]
        self.assertEqual(len(checkpoints), 3)
        self.assertEqual(list(DIAG['CHECKPOINTS']), checkpoints)

    def test_nine_passes_with_concrete_or_deferred_theory_ids(self):
        for deferred in (False, True):
            root, rows = fixture(deferred)
            DIAG['require_passed'](root, rows)

    def test_missing_empty_skipped_failed_duplicate_or_wrong_rows_fail(self):
        for change in (
            lambda rows: rows.remove(rows[-1]),
            lambda rows: rows.clear(),
            lambda rows: rows[-1].set('outcome', 'NotExecuted'),
            lambda rows: rows[-1].set('outcome', 'Failed'),
            lambda rows: rows[-1].set('testName', rows[-2].get('testName')),
            lambda rows: rows[-1].set('executionId', rows[-2].get('executionId')),
            lambda rows: rows[-1].set('testId', rows[0].get('testId')),
            lambda rows: rows[-1].set('testName', DIAG['TEST_CLASS'] + '.' + DIAG['CRASH']),
            lambda rows: rows[-1].set('testName', DIAG['TEST_CLASS'] + '.ChildParksUntilTheCheckpointAndWaits'),
        ):
            root, rows = fixture()
            change(rows)
            with self.assertRaises(ValueError):
                DIAG['require_passed'](root, rows)

    def test_invalid_run_counters_and_duplicate_definitions_fail(self):
        for path, key, value in (
            ('./{*}ResultSummary', 'outcome', 'Aborted'),
            ('./{*}ResultSummary/{*}Counters', 'notExecuted', '1'),
            ('./{*}ResultSummary/{*}Counters', 'executed', '8'),
        ):
            root, rows = fixture()
            root.find(path).set(key, value)
            with self.assertRaises(ValueError):
                DIAG['require_passed'](root, rows)
        root, rows = fixture()
        definitions = root.find('./{*}TestDefinitions')
        definitions.append(definitions[0])
        with self.assertRaisesRegex(ValueError, 'duplicate TRX method definition'):
            DIAG['require_passed'](root, rows)

    def test_requires_exactly_one_parseable_original_trx(self):
        with tempfile.TemporaryDirectory() as temp:
            results = Path(temp)
            with self.assertRaises(ValueError):
                DIAG['read_trx'](results)
            original = results / 'original.trx'
            original.touch()
            with self.assertRaises(ET.ParseError):
                DIAG['read_trx'](results)
            root, _ = fixture()
            ET.ElementTree(root).write(original)
            DIAG['read_trx'](results)
            (results / 'duplicate.trx').write_bytes(original.read_bytes())
            with self.assertRaises(ValueError):
                DIAG['read_trx'](results)


if __name__ == '__main__':
    unittest.main()
