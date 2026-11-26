"""Turns failed tests from .trx result files into GitHub Actions error annotations.

The annotations appear on the run's summary page, so a failure can be read without opening (or downloading) the
raw job log. Usage: python3 scripts/ci/report-failed-tests.py <results-directory>
"""

import pathlib
import sys
import xml.etree.ElementTree as ElementTree

NAMESPACE = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
MAXIMUM_LENGTH = 3000


def escape(text: str) -> str:
    # Workflow command encoding: % first, then line breaks.
    return text.replace("%", "%25").replace("\r", "").replace("\n", "%0A")


def main(results_directory: str) -> int:
    failed = 0
    for path in sorted(pathlib.Path(results_directory).rglob("*.trx")):
        root = ElementTree.parse(path).getroot()
        for result in root.iterfind(".//t:UnitTestResult", NAMESPACE):
            if result.get("outcome") != "Failed":
                continue
            failed += 1
            message = result.findtext("t:Output/t:ErrorInfo/t:Message", default="", namespaces=NAMESPACE).strip()
            stack = result.findtext("t:Output/t:ErrorInfo/t:StackTrace", default="", namespaces=NAMESPACE).strip()
            stack = "\n".join(stack.splitlines()[:8])
            body = f"{message}\n{stack}".strip()[:MAXIMUM_LENGTH]
            print(f"::error title={escape(result.get('testName', 'Test'))}::{escape(body)}")
    print(f"{failed} failed test(s) reported.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "test-results"))
