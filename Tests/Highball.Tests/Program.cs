using Highball.Tests;

// The test named runs inside the game as it's played: the game started as Highball.exe starts it, the test stepped once a frame on its
// thread (Runner), till it's done or out of time; what it found in Tests/Results/<test>/.
var tests = new ITest[] { new LocoPortraits("sd70ac-portraits", "sd70ac"), new LocoViews(), new CabGpu(), new SnowChase(), new DriveAway(), new DriveAway("plow-spray", 0.5f, 8, 30.0), new WaterSpray(), new WeatherCheck(), new CabPlow(), new BareGround(), new CarView("well-car", "wellcar_nsc_53"), new SignalCab(), new PtcCab(), new PtcCab("ptc-cab-curve", 1025035.0, -444457.0), new PoleWires(), new PoleLights(), new UtilityGuidesTest(), new UtilityFetchAll(), new TurnoutPair(), new TurnoutCant(), new TurnoutCant(41), new WyeLook(), new RouteSignals(), new Stage3(), new Board(), new BoardPagesTest(), new SimplifyTest(), new AuditTest(), new MilepostsTest(), new EditingTest(), new EditorV4Look(), new EditorV5Look(), new DriveDash(), new VehicleDetails(), new CouplingDetails(), new WreckDetails(), new EditorWindows(), new MenuScreens(), new MenuSizes(), new ScenarioWorlds(), new SavedTrains(), new PlayWindows(), new PlayWindows("consist"), new PlayWindows("left"), new PlayWindows("lineup"), new PlayWindows("weather"), new PlayWindows("map-keys"), new MapTest(), new PopOutTest(), new PopOutDriving(), new SystemWindowsTest(), new OpsWindows(), new Hoses(), new HoseTops(), new FreightCars(), new BoardTop(), new MaterialsLook(), new GradingCajon(), new JoinCajon(), new CloudSky(), new CloudPictures(), new CloudSky("cloud-storm", true), new CloudCost(), new CloudEvolve(), new WallsLook(), new FenceLookTest(), new FenceLookTest(true), new FenceLookTest(gates: true), new GateClick(), new OutlinesLook(), new OutlineEnds(), new OutlineTypes(), new GroundLook(false), new GroundLook(true), new OsmWater(), new CabInterior("cab-interior", 0), new CabInterior("cab-interior-early", 1), new CabInterior("cab-interior-csx", 2), new CabInterior("cab-interior-csx-early", 3), new CabScreensLook(), new CabScreensLook("cab-screens-ns", "es44ac", 0), new TravelLag(), new TravelLag("travel-lag-back", true), new GrassCost(), new CarShopLook(), new SteelCenterLook(), new PavedLook(), new RoadTrafficLook(), new IndoorSun(false), new IndoorSun(true), new LampGlow(false), new LampGlow(true), new IndoorLook(false), new IndoorLook(true), new LampLeaks(false), new LampLeaks(true), new LampLeaks(true, time: true) };
if (args is [RouteRoundTrip.Name])
    return RouteRoundTrip.Check();
if (args is [AutoRamp.Name])
    return AutoRamp.Check();
if (args is [BuildingWires.Name, var wired])
    return BuildingWires.Check(wired);
if (args is [PowerPlant.Name])
    return PowerPlant.Check();
if (args is [StackSmokeLook.Name, .. var smokes])
    return StackSmokeLook.Check(smokes);
if (args is [YardGroundLook.Name, .. var yards])
    return YardGroundLook.Check(yards);
if (args is [VehicleLook.Name, .. var looked])
    return VehicleLook.Check(looked);
if (args is [ScrapYard.Name])
    return ScrapYard.Check();
if (args is [IntermodalYard.Name])
    return IntermodalYard.Check();
if (args is [VehicleKinds.Name])
    return VehicleKinds.Check();
if (args is [VehicleParts.Name])
    return VehicleParts.Check();
if (args is [SteelCenterTrack.Name])
    return SteelCenterTrack.Check();
if (args is [TrackLook.Name, .. var trackViews])
    return TrackLook.Check(trackViews);
if (args is [FarLightsLook.Name, .. var farViews])
    return FarLightsLook.Check(farViews);
if (args is [Frogs.Name])
    return Frogs.Check();

if (args is [OilMats.Name])
    return OilMats.Check();
if (args is [DiamondsCheck.Name])
    return DiamondsCheck.Check();
if (args is [TrackEnds.Name])
    return TrackEnds.Check();
if (args is [PoleSides.Name])
    return PoleSides.Check();
if (args is [SignalPads.Name])
    return SignalPads.Check();
if (args is [PavedTrack.Name])
    return PavedTrack.Check();
if (args is [LevelSwitches.Name])
    return LevelSwitches.Check();
if (args is [BridgeTrackRuns.Name])
    return BridgeTrackRuns.Check();
if (args is [BridgeTrackRuns.Look, .. var bridgeViews])
    return BridgeTrackRuns.Pictures(bridgeViews);
if (args is [MovingBridgeRuns.Name])
    return MovingBridgeRuns.Check();
if (args is [DerailRuns.Name])
    return DerailRuns.Check();
if (args is [WorkSignRuns.Name])
    return WorkSignRuns.Check();
if (args is [GateRuns.Name])
    return GateRuns.Check();
if (args is [FenceLaying.Name])
    return FenceLaying.Check();
if (args is [WallCuts.Name])
    return WallCuts.Check();
if (args is ["ground-paint"])
    return GroundPaints.Check();
if (args is ["flight-cost", var flight])
    return FlightCost.Check(flight);
if (args is ["flight-cost", var flown, var part])
    return FlightCost.Check(flown, part);
if (args is [FlightGrading.Name, var graded])
    return FlightGrading.Check(graded);
if (args is ["flight-tunnels", var bored])
    return FlightGrading.Tunnels(bored);
if (args is ["flight-bridges", var bridged, var file])
    return FlightGrading.Bridges(bridged, file);
if (args is ["edit-cost", var edited])
    return EditCost.Check(edited);
if (args is [VramReport.Name])
    return VramReport.Check();
if (args is [KeptTexturesCheck.Name, var keptRoute])
    return KeptTexturesCheck.Check(keptRoute);
if (args is [PaintSquaresCheck.Name])
    return PaintSquaresCheck.Check();
if (args is ["flight-paint"])
    return FlightGrading.Paint();
if (args is ["building-heights"])
    return BuildingHeights.Check();
if (args is [GrassLook.Name, .. var times])
    return GrassLook.Check(times);
if (args is [RockLook.Name, .. var rocks])
    return RockLook.Check(rocks);
if (args is [DeadLook.Name, .. var deadWood])
    return DeadLook.Check(deadWood);
if (args is [OakLook.Name, .. var oaks])
    return OakLook.Check(oaks);
if (args is [GrassPicturesCheck.Name])
    return GrassPicturesCheck.Check();
if (args is ["ground-mix"])
    return GroundMixes.Check();
if (args is ["outline-shapes"])
    return OutlineShapes.Check();
if (args is [BridgeSpans.Name])
    return BridgeSpans.Check();
if (args is [BridgeTruss.Name])
    return BridgeTruss.Check();
if (args is [BridgePlate.Name])
    return BridgePlate.Check();
if (args is [RoadGaps.Name])
    return RoadGaps.Check();
if (args is [RoadGaps.Name, "route"])
    return RoadGaps.Route();
if (args is [RoadGaps.Name, "route", _, _, _, _])
{
    RoadGaps.Line = [.. args[2..].Select(a => double.Parse(a, System.Globalization.CultureInfo.InvariantCulture))];
    return RoadGaps.Route();
}
if (args is [BridgesTunnels.Name])
    return BridgesTunnels.Check();
if (args is [Precision.Name])
    return Precision.Check();
if (args is [Dispatching.Name])
    return Dispatching.Check();
if (args is [TmdsTest.Name])
    return TmdsTest.Check();
if (args is [SystemData.Name])
    return SystemData.Check();
if (args is [HoseEnds.Name])
    return HoseEnds.Check();
if (args is [VehicleSpecs.Name])
    return VehicleSpecs.Check();
if (args is [BoardData.Name])
    return BoardData.Check();
if (args is [TrackWarnings.Name])
    return TrackWarnings.Check();
if (args is [PtcStart.Name])
    return PtcStart.Check();
if (args is [DynamicBuff.Name])
    return DynamicBuff.Check();
if (args is [LocoInstruments.Name])
    return LocoInstruments.Check();
if (args is [PtcBrakes.Name])
    return PtcBrakes.Check();
if (args is [PtcMap.Name])
    return PtcMap.Check();
if (args is [RoadCurbs.Name])
    return RoadCurbs.Check();
if (args is [RoadCurbs.Name, "look", ..])
    return RoadCurbs.Look(args[2..]);
if (args is [RoadTypes.Name])
    return RoadTypes.Check();
if (args is [RoadTypes.Name, "look"])
    return RoadTypes.Look();
if (args is [RoadTypes.Name, "before"])
    return RoadTypes.Before();
if (args is [OneWayRoads.Name])
    return OneWayRoads.Check();
if (args is [TunnelRoute.Name])
    return TunnelRoute.Check();
if (args is [TunnelGround.Name])
    return TunnelGround.Check();
if (args is [JoinCurves.Name])
    return JoinCurves.Check();
if (args is [PtcMapRoute.Name])
    return PtcMapRoute.Check();
if (args is [PtcSignals.Name])
    return PtcSignals.Check();
if (args is [BoardLights.Name])
    return BoardLights.Check();
if (args is [PtcOrders.Name])
    return PtcOrders.Check();
if (args is [DwarfLunar.Name])
    return DwarfLunar.Check();
if (args is [AiControl.Name])
    return AiControl.Check();
if (args is [Warrants.Name])
    return Warrants.Check();
if (args is [Schedule.Name])
    return Schedule.Check();
if (args is [Clock.Name])
    return Clock.Check();
if (args is [GraphicsPresetRuns.Name])
    return GraphicsPresetRuns.Check();
if (args is [AiEngineerRuns.Name])
    return AiEngineerRuns.Check();
if (args is [AiDispatch.Name])
    return AiDispatch.Check();
if (args is [AiMeets.Name])
    return AiMeets.Check();
if (args is [AiYards.Name])
    return AiYards.Check();
if (args is [AiWarrants.Name])
    return AiWarrants.Check();
if (args is [AiHandover.Name])
    return AiHandover.Check();
if (args is [RouteMeet.Name])
    return RouteMeet.Check();
if (args is [RouteDay.Name, ..])
    return RouteDay.Check(args[1..]);
if (args is [IndustryDemand.Name])
    return IndustryDemand.Check();
if (args is [CurvedTurnouts.Name])
    return CurvedTurnouts.Check();
if (args is [RouteFollow.Name])
    return RouteFollow.Check();
if (args is [AiRunning.Name])
    return AiRunning.Check();
if (args is [AiLookahead.Name])
    return AiLookahead.Check();
if (args is [Operations.Name])
    return Operations.Check();
if (args is [InterlockingScenes.Name])
    return InterlockingScenes.Check();
if (args.Length == 0 || tests.FirstOrDefault(t => t.Name == args[0]) is not { } test)
{
    Console.WriteLine($"Tests: {string.Join(", ", tests.Select(t => t.Name))}");
    return 2;
}

return Runner.Run(test);
