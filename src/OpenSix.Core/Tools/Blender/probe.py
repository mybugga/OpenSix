"""What OpenSix's model porter needs from this Blender: prints one line, OPENSIX_PROBE {json}:
version, the Sollumz add-on's version when enabled (null otherwise), whether its PyMateria library imports.

    blender --background --python probe.py
"""
import json

import addon_utils
import bpy

sollumz = None
for module in addon_utils.modules():
    if module.__name__.endswith("sollumz"):
        enabled, loaded = addon_utils.check(module.__name__)
        if enabled or module.__name__ in bpy.context.preferences.addons:
            info = addon_utils.module_bl_info(module)
            version = info.get("version")
            sollumz = ".".join(str(v) for v in version) if isinstance(version, tuple) else str(version or "enabled")
            break

try:
    import pymateria  # noqa: F401  (Sollumz's optional library for binary .ydd/.yft/.ytd)
    pymateria_ok = True
except ImportError:
    pymateria_ok = False

print("OPENSIX_PROBE " + json.dumps({"version": bpy.app.version_string.split(" ")[0], "sollumz": sollumz, "pymateria": pymateria_ok}))
