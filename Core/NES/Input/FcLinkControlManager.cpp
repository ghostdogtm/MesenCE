#include "pch.h"
#include "NES/Input/FcLinkControlManager.h"
#include "NES/Input/FcLinkCable.h"
#include "NES/NesConsole.h"
#include "Shared/Emulator.h"
#include "Shared/EmuSettings.h"

FcLinkControlManager::FcLinkControlManager(NesConsole* console) : NesControlManager(console)
{
	_cable.reset(new FcLinkCable(_emu, console));

	if(!console->IsVsMainConsole()) {
		//Remove SystemActionManager (reset/power buttons) from the second console
		_systemDevices.clear();
		RegisterInputProvider(this);
	}

	AddSystemControlDevice(_cable);
}

FcLinkControlManager::~FcLinkControlManager()
{
	UnregisterInputProvider(this);
}

ControllerType FcLinkControlManager::GetPadType(ControllerType configuredType)
{
	switch(configuredType) {
		case ControllerType::NesController:
		case ControllerType::FamicomController:
		case ControllerType::FamicomControllerP2:
			return configuredType;

		default:
			return ControllerType::NesController;
	}
}

void FcLinkControlManager::RegisterPad(ControllerType configuredType, uint8_t port, bool connected)
{
	shared_ptr<BaseControlDevice> device = CreateControllerDevice(GetPadType(configuredType), port);
	if(device) {
		if(!connected) {
			device->Disconnect();
		}
		RegisterControlDevice(device);
	}
}

void FcLinkControlManager::UpdateControlDevices()
{
	NesConfig& cfg = _emu->GetSettings()->GetNesConfig();
	if(_emu->GetSettings()->IsEqual(_prevLinkConfig, cfg) && _controlDevices.size() > 0) {
		//Do nothing if configuration is unchanged
		return;
	}

	auto lock = _deviceLock.AcquireSafe();

	ClearDevices();

	if(_console->GetFcLinkMode() == FcLinkMode::Loopback) {
		//One console with the loopback plug: both controller ports work as usual
		RegisterPad(cfg.Port1.Type, 0, true);
		RegisterPad(cfg.Port2.Type, 1, true);
	} else if(_console->IsVsMainConsole()) {
		RegisterPad(cfg.Port1.Type, 0, true);
		//Player 2's input is recorded here but sent to the second console - see SetInput()
		RegisterPad(cfg.Port2.Type, 1, false);
	} else {
		RegisterPad(cfg.Port2.Type, 0, true);
	}
}

bool FcLinkControlManager::SetInput(BaseControlDevice* device)
{
	if(device->GetPort() != 0) {
		return false;
	}

	NesControlManager* mainControlManager = (NesControlManager*)_console->GetVsMainConsole()->GetControlManager();
	if(mainControlManager) {
		shared_ptr<BaseControlDevice> mainDevice = mainControlManager->GetControlDevice(1);
		if(mainDevice) {
			device->SetRawState(mainDevice->GetRawState());
		}
	}
	return true;
}

void FcLinkControlManager::Reset(bool softReset)
{
	NesControlManager::Reset(softReset);
	_cable->ResetLines();
}
