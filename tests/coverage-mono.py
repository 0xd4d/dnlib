#!/usr/bin/env python3
"""Converts the XML file of Mono's coverage profiler to a Cobertura XML file.

usage: coverage-mono.py [--lines-of <Cobertura file>]... <Mono coverage file> <Cobertura file>

Mono's coverage profiler (mono --profile=coverage:output=<file>) writes the execution count of every sequence
point of the methods of the loaded assemblies, with the source file and line from the PDB files. The Cobertura
file has the lines that ran (a line ran if any sequence point on it ran), so coverage-summary.py and
coverage-html.py can merge it with the reports of dotnet-coverage. It has no branch coverage.

The lines that didn't run are left out: the mono leg only runs a few tests on dnlib's net45 build, and the code
that only exists in that build (eg. #if blocks) would be counted as uncovered lines and lower the total.
--lines-of (the reports of the other legs, eg. net10.0) also leaves out the lines that ran but that those
reports don't have, so the total doesn't get higher either: the report can only make lines covered. The code it
tests (AssemblyResolver's Mono code) isn't in #if blocks, so the other reports have its lines.
"""
import argparse
import collections
import sys
import xml.etree.ElementTree as ET

# A sequence point that has no source line (eg. the code that the compiler added after an await)
HIDDEN_LINE = 0xFEEFEE


def read_lines(mono_file):
    """Returns {(source file, class name): {line number: hits}}"""
    classes = collections.defaultdict(dict)
    for _, element in ET.iterparse(mono_file, events=("end",)):
        if element.tag != "method":
            continue
        filename = element.get("filename") or ""
        if filename:
            lines = classes[(filename, element.get("class") or "")]
            for statement in element.iter("statement"):
                number = int(statement.get("line"))
                hits = int(statement.get("counter"))
                if 0 < number < HIDDEN_LINE and hits > 0:
                    lines[number] = max(lines.get(number, 0), hits)
        element.clear()
    return classes


def read_known_lines(cobertura_files):
    """Returns {source file: set of line numbers} of the Cobertura files"""
    known = collections.defaultdict(set)
    for cobertura_file in cobertura_files:
        for _, element in ET.iterparse(cobertura_file, events=("end",)):
            if element.tag == "class":
                lines = known[normalize(element.get("filename") or "")]
                for line in element.iter("line"):
                    lines.add(int(line.get("number")))
                element.clear()
    return known


def normalize(filename):
    return filename.replace("\\", "/")


def keep_known_lines(classes, known):
    for (filename, _), lines in classes.items():
        known_lines = known.get(normalize(filename), set())
        for number in [number for number in lines if number not in known_lines]:
            del lines[number]


def write_cobertura(classes, cobertura_file):
    coverage = ET.Element("coverage", version="1.9")
    package = ET.SubElement(ET.SubElement(coverage, "packages"), "package", name="mono")
    class_elements = ET.SubElement(package, "classes")
    for (filename, class_name), lines in sorted(classes.items()):
        if not lines:
            continue
        class_element = ET.SubElement(class_elements, "class", name=class_name, filename=filename)
        ET.SubElement(class_element, "methods")
        line_elements = ET.SubElement(class_element, "lines")
        for number, hits in sorted(lines.items()):
            ET.SubElement(line_elements, "line", number=str(number), hits=str(hits), branch="False")
    ET.ElementTree(coverage).write(cobertura_file, encoding="utf-8", xml_declaration=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--lines-of", action="append", default=[], metavar="COBERTURA_FILE",
                        help="only write the lines that this report has (can be given several times)")
    parser.add_argument("mono_file")
    parser.add_argument("cobertura_file")
    args = parser.parse_args()
    classes = read_lines(args.mono_file)
    if args.lines_of:
        keep_known_lines(classes, read_known_lines(args.lines_of))
    write_cobertura(classes, args.cobertura_file)
    return 0


if __name__ == "__main__":
    sys.exit(main())
