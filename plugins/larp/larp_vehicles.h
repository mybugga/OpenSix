#pragma once

#include <string>

// Addon vehicles: reads <path> (mods\opensix\vehicles.txt), lines "<new model> <donor model>", and gives each new model a
// vehicle model info, made from a copy of the donor's model-info record (type 0xE59AA857 of lights_and_vehicleinfo,
// GTA V's CVehicleModelInfo init data) with the new model name. The new model's registry record (vehicles_<class>.psin)
// and fragment entry come from the archive redirects and additions.
// <ownLookSwitch> (mods\opensix\dev\vehicles-ownlook.txt) turns on a research switch when it exists.
void StartAddonVehicles(const std::wstring& path, const std::wstring& ownLookSwitch);
