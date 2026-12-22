using Highball.Tests;

// The test named runs inside the game as it's played: the game started as Highball.exe starts it, the test stepped once a frame on its
// thread (Runner), till it's done or out of time; what it found in Tests/Results/<test>/.
var tests = new ITest[] { new LocoViews(), new CabGpu(), new SnowChase(), new DriveAway(), new DriveAway("plow-spray", 0.5f, 8, 30.0), new WaterSpray(), new WeatherCheck(), new CabPlow(), new BareGround(), new CarView("well-car", "wellcar_nsc_53"), new SignalCab(), new PtcCab(), new PtcCab("ptc-cab-curve", 1025035.0, -444457.0), new PoleWires(), new PoleLights(), new UtilityGuidesTest(), new UtilityFetchAll(), new TurnoutPair(), new TurnoutCant(), new TurnoutCant(41), new WyeLook(), new RouteSignals(), new Stage3(), new Board(), new BoardPagesTest(), new SimplifyTest(), new AuditTest(), new MilepostsTest(), new EditingTest(), new MapTest(), new PopOutTest(), new PopOutDriving(), new SystemWindowsTest(), new OpsWindows(), new Hoses(), new HoseTops(), new FreightCars(), new BoardTop(), new MaterialsLook(), new GradingCajon(), new JoinCajon(), new CloudSky(), new CloudSky("cloud-storm", true), new CabInterior("cab-interior", 0), new CabInterior("cab-interior-early", 1), new CabInterior("cab-interior-csx", 2), new CabInterior("cab-interior-csx-early", 3), new CabScreensLook(), new CabScreensLook("cab-screens-ns", "es44ac", 0), new TravelLag(), new TravelLag("travel-lag-back", true), new GrassCost() };
if (args is [RouteRoundTrip.Name])
    return RouteRoundTrip.Check();
if (args is [LevelSwitches.Name])
    return LevelSwitches.Check();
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
if (args is [PtcBrakes.Name])
    return PtcBrakes.Check();
if (args is [PtcMap.Name])
    return PtcMap.Check();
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
