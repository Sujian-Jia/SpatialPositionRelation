#pragma once
#include <cstdint>

// Included by the staged native main.cpp via Spr7Api.cpp, using its scenario configuration.
namespace {
class Session {
public:
 explicit Session(const SimulationSettings& settings)
     : cfg(settings), model(makeParameters(cfg)), collision(cfg.collision),
       control(cfg.controller), separator(cfg.separation) {}

 void Advance(double dt) {
   const State& x=model.GetState();
   const DockMode previous=model.GetMode();
   const DockDiagnostics d=model.Inspect(x);
   in=Inputs{};
   in.control=control.Calculate(t,x,previous,model.Parameters(),cfg.scenario);
   if(firstLockRequest<0 && in.control.requestLock)firstLockRequest=t;
   if(firstLock>=0 && t>=firstLock+cfg.holdSeconds &&
       (previous==DockMode::StationLocked||previous==DockMode::ArmCaptured))
     in.control.requestRelease=true;
   if(cfg.enablePlume)plume.Evaluate(t,x,in.loads.plume);
   if(cfg.enableCollision)
     collision.Evaluate(t,model,x,d,previous,cfg.scenario,true,false,in);
   else {
     in.control.requestContact=false;
     in.control.requestLock=false;
     in.control.requestArmCapture=false;
   }
   if(cfg.enableSeparation && previous==DockMode::Separated)
     separator.Evaluate(model,x,d,in);
   model.AdvanceFast(in,dt);
   t+=dt;
   const DockMode mode=model.GetMode();
   if(mode!=previous) {
     collision.RegisterModeChange(t,mode);
     if(mode==DockMode::ArmCaptured)armCapture=t;
     if(mode==DockMode::StationLocked)firstLock=t;
     if(mode==DockMode::Separated)release=t;
   }
 }

 const SimulationSettings cfg;
 DockingDynamics model;
 Inputs in;
 double t=0.,firstLock=-1.,armCapture=-1.,release=-1.,firstLockRequest=-1.;
 std::uint32_t step=0;
 ExternalContactDemo collision;

private:
 DockingPDController control;
 ExternalPlumeDemo plume;
 ExternalSeparationDemo separator;
};
} // namespace


