"""Run the Windows regressions and reject partial or skipped test results."""
from collections import Counter
from pathlib import Path
import subprocess
import sys
import xml.etree.ElementTree as ET


CASES = (
    'InspectorMiniReaderKeysTests.DownloadsVideoStageUsesThePictureAndPlayButtonForDifferentActions(mediaTab: False)',
    'InspectorMiniReaderKeysTests.DownloadsVideoStageUsesThePictureAndPlayButtonForDifferentActions(mediaTab: True)',
    'InspectorMiniReaderKeysTests.MediaStageVideoUsesTheSharedTransportInANarrowDock(placement: Right, height: 0)',
    'InspectorMiniReaderKeysTests.MediaStageVideoUsesTheSharedTransportInANarrowDock(placement: Bottom, height: 700)',
    'InspectorMiniReaderKeysTests.MediaStageVideoUsesTheSharedTransportInANarrowDock(placement: Bottom, height: 800)',
    'MediaTrashWorkflowTests.CapacityStopsTheBatchAndUndoOnlyRestoresTheCommittedPark',
    'GalleryControlsHandleTests.SeparateVideoOverlayRootRoutesMotionAndKeysToTheSameHandleState',
    'GalleryControlsHandleTests.RetiringAnOpaqueVideoOverlayReturnsKeyboardFocusToTheGallery',
)
PREFIX = 'MeowChan.DesktopTests.'


def verify(report):
    results = ET.parse(report).findall('.//{*}UnitTestResult')
    expected = Counter(PREFIX + name for name in CASES)
    actual = Counter(row.get('testName') for row in results)
    if expected != actual:
        raise ValueError(f'Incomplete Windows selection. Missing {expected - actual}, extra {actual - expected}')
    for row in results:
        if row.get('outcome') != 'Passed':
            raise ValueError(f"{row.get('testName')} {row.get('outcome')}: {row.findtext('.//{*}Message')}")


def main(output):
    output.mkdir(parents=True, exist_ok=True)
    report = output / 'windows.trx'
    if report.exists():
        raise FileExistsError(report)
    methods = sorted({case.partition('(')[0] for case in CASES})
    selection = '|'.join('FullyQualifiedName=' + PREFIX + method for method in methods)
    subprocess.run(['dotnet', 'test', 'tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj',
                    '-c', 'Release', '--no-build', '--no-restore', '--filter', selection,
                    '--logger', 'trx;LogFileName=' + report.name, '--results-directory', str(output.resolve())],
                   check=True)
    verify(report)


if __name__ == '__main__':
    main(Path(sys.argv[1]))
