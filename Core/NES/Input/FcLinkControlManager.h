#pragma once
#include "pch.h"
#include "NES/NesControlManager.h"
#include "Shared/Interfaces/IInputProvider.h"

class FcLinkCable;

//Controllers of a console that has the FC-LINK cable (or its loopback plug) in the expansion port.
//With two consoles each one has a single pad; player 2's pad is wired to the second console.
class FcLinkControlManager : public NesControlManager, public IInputProvider
{
private:
	NesConfig _prevLinkConfig = {};
	shared_ptr<FcLinkCable> _cable;

	ControllerType GetPadType(ControllerType configuredType);
	void RegisterPad(ControllerType configuredType, uint8_t port, bool connected);

public:
	FcLinkControlManager(NesConsole* console);
	virtual ~FcLinkControlManager();

	FcLinkCable* GetCable() { return _cable.get(); }

	void UpdateControlDevices() override;
	bool SetInput(BaseControlDevice* device) override;
	void Reset(bool softReset) override;
};
