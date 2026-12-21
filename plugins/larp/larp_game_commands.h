#pragma once

#include <string>
#include <vector>

// The console commands that use the game. Each takes its arguments (the words after its name), checks them on the
// window thread, and does its work as a job on the script thread, printing one line with the result or the reason it
// failed.

using Args = std::vector<std::wstring>;

void ModelCommand(const Args& args);
void VehicleCommand(const Args& args);
void PedCommand(const Args& args);
void ObjectCommand(const Args& args);
void SpawnAnyCommand(const Args& args);
void DeleteCommand(const Args& args);
void ClearSpawnedCommand(const Args& args);
void WeaponCommand(const Args& args);
void SetModelCommand(const Args& args);
void AnimCommand(const Args& args);
void StopAnimCommand(const Args& args);
void SoundCommand(const Args& args);
void InfoCommand(const Args& args);
void TeleportCommand(const Args& args);
void PositionCommand(const Args& args);
void TimeCommand(const Args& args);
void FreezeTimeCommand(const Args& args);
void WeatherCommand(const Args& args);
void FreezeWeatherCommand(const Args& args);
void GodCommand(const Args& args);
void HealCommand(const Args& args);
void NoclipCommand(const Args& args);
void FixCommand(const Args& args);
void LightsCommand(const Args& args);
void ExtraCommand(const Args& args);

// The weather names `weather` knows.
std::vector<std::wstring> WeatherNames();
// Per-frame work: god mode kept on, noclip movement.
void GameCommandsFrame();
