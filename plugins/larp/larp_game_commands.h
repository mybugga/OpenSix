#pragma once

#include <string>
#include <vector>

#include "larp_natives.h"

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
void WearCommand(const Args& args);
void AnimCommand(const Args& args);
void StopAnimCommand(const Args& args);
void NearCommand(const Args& args);
void SceneCommand(const Args& args);
void WalkCommand(const Args& args);
void SoundCommand(const Args& args);
void ParticleCommand(const Args& args);
void InfoCommand(const Args& args);
void TeleportCommand(const Args& args);
void PositionCommand(const Args& args);
void SeatCommand(const Args& args);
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
void DoorCommand(const Args& args);

// Drops what a ped wore before its first `wear`: a ped made later can get a deleted one's handle. On the script thread.
void ForgetOutfit(const Guid& ped);
// Once a frame, before the jobs: forgets what peds wore that are gone, and everything when a save was loaded.
void OutfitFrame();
// Once a frame, before the jobs: ends the effects `particle loop` started when a save is loaded.
void ParticleFrame();
// The words that can come after an animation's clip, or after one of these words.
std::vector<std::wstring> AnimWords(const std::wstring& before);
// The weather names `weather` knows.
std::vector<std::wstring> WeatherNames();
// Per-frame work: god mode kept on, noclip movement.
void GameCommandsFrame();
