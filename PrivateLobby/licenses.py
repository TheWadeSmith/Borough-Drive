"""Ship dependency notices alongside the frozen game transport."""
import importlib.metadata
from pathlib import Path
import sys
import zipfile

with zipfile.ZipFile(Path(sys.argv[1]) / "Third-party notices.zip", "w", zipfile.ZIP_DEFLATED) as archive:
    archive.write(Path(sys.base_prefix) / "LICENSE.txt", "Python-LICENSE.txt")
    for distribution in importlib.metadata.distributions():
        for item in distribution.files or ():
            if ".." in item.parts or not any(tag in item.name.lower() for tag in ("license", "copying", "notice", "copyright")):
                continue
            source = distribution.locate_file(item)
            if source.is_file():
                archive.write(source, str(item))

