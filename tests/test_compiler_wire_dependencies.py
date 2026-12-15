import re
import unittest
import xml.etree.ElementTree as ET
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


class CompilerWireDependencyTests(unittest.TestCase):
    def test_linked_wire_has_no_host_read_metering_dependencies(self):
        project = ROOT / "MeowChan.PluginCompiler" / "MeowChan.PluginCompiler.csproj"
        sources = ET.parse(project).findall("./ItemGroup/Compile")
        wire = next(node for node in sources if node.get("Link") == "CompilerWire.cs")
        source = (project.parent / wire.attrib["Include"]).read_text(encoding="utf-8")
        host_types = r"\b(?:SourceCounters|TransferMeter|IntegrityReadMeter|BandwidthLimiter)\b"
        self.assertIsNone(re.search(host_types, source), "CompilerWire is also built without libmeowchan")
