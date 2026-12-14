using WMT.Core.Ini;
using WMT.Core.Protocol;
using WMT.Core.Vehicles;
using WMT.Core.Tuning;
using Xunit;
using Xunit.Abstractions;

namespace WMT.Core.Tests;

public class TuneCodecTests(ITestOutputHelper o)
{
    // Gated on YOUR files. The strongest check available without a car: your real tune, laid out into ECU memory by the INI's own rules,
    // then decoded back, must reproduce every value TunerStudio saved.
    [Fact]
    public void RealTune_survives_a_round_trip_through_the_ecu_memory_layout()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null) return;
        var want = MsqValues.Load(msq);
        bool f = want["tempUnits"].Text.TrimEnd().EndsWith('F');                                  // the tune says which unit its temperatures are in
        var d = ConstantsDefinition.Load(ini, !f, OxygenMode.WidebandAfr);
        o.WriteLine($"pages={d.Pages.Count} constants={d.Constants.Count} unresolved={d.Unresolved.Count}: {string.Join(",", d.Unresolved.Take(15))}");
        var pages = TuneCodec.Encode(d, want);
        var got = TuneDecoder.DecodeAuto(ini, OxygenMode.WidebandAfr, pages, out _, out var skipped).ToDictionary(v => v.Name);
        int compared = 0; var bad = new List<string>(); var missing = new List<string>();
        foreach (var c in d.Constants)
        {
            if (!want.TryGetValue(c.Name, out var w)) { missing.Add(c.Name); continue; }
            var g = got[c.Name]; compared++;
            bool ok = c.Kind == ConstKind.Bits ? g.Text == w.Text
                : g.Numbers.Length == w.Numbers.Length && g.Numbers.Zip(w.Numbers).All(p => Math.Abs(p.First - p.Second) <= 1e-6 * Math.Max(1, Math.Abs(p.Second)));
            if (!ok) bad.Add($"{c.Name} want={(c.Kind == ConstKind.Bits ? w.Text : string.Join(' ', w.Numbers.Take(4)))} got={(c.Kind == ConstKind.Bits ? g.Text : string.Join(' ', g.Numbers.Take(4)))}");
        }
        o.WriteLine($"compared={compared} bad={bad.Count} notInMsq={missing.Count} skipped={skipped.Count}");
        foreach (var b in bad.Take(25)) o.WriteLine("  BAD " + b);
        foreach (var n in new[] { "no_skip_pulses", "crankingRPM" }) { var c = d.Constants.First(x => x.Name == n); o.WriteLine($"DBG {n} page={c.Page} off={c.Offset} type={c.Type} scale={c.Scale} tr={c.Translate} want={string.Join(',', want[n].Numbers)} kind={want[n].Kind} byte={pages[c.Page - 1][c.Offset]}"); }
        Assert.True(compared > 2000);
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(10)));
    }
}

public class TuneReadFlowTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wmt-tr-" + Guid.NewGuid().ToString("N"));
    public TuneReadFlowTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    // A small synthetic INI with two pages, one of each constant kind, a macro-based option list and a checksum command.
    const string Consts = @"[Constants]
   endianness = big
   nPages = 2
   pageSize = 64, 64
   pageIdentifier = ""\$tsCanId\x04"", ""\$tsCanId\x05""
   pageReadCommand = ""r%2i%2o%2c"", ""r%2i%2o%2c""
   crc32CheckCommand = ""k%2i\x00\x00\x00\x04"", ""k%2i\x00\x00\x00\x04""
#define OPTS = ""Off"", ""On""
page = 1
   reqFuel = scalar, U16, 0, ""ms"", 0.001, 0.0, 0, 65, 2
   nCyl = bits, U08, 2, [0:4], ""INVALID"", ""1"", ""2"", ""3"", ""4""
   flag = bits, U08, 3, [0:0], $OPTS
   veMini = array, U08, 4, [3x2], ""%"", 1, 0, 0, 255, 0
page = 2
   tempUnits = bits, U08, 0, [0:0], ""Coolant/MAT Tables in °C"", ""Coolant/MAT Tables in °F""
   wue = array, S16, 2, [4], ""%"", 0.1, 0, 0, 400, 1
";
    static readonly string Ini = EngineTests.MiniIni.Replace("\r\n", "\n").Replace("[Constants]\n   endianness          = big", Consts.Replace("\r\n", "\n"));   // same result whatever line endings the source file was checked out with

    static string IniPath(string d) { var p = Path.Combine(d, "t.ini"); File.WriteAllText(p, Ini, System.Text.Encoding.Latin1); return p; }

    static (Dictionary<string, TuneValue> want, ConstantsDefinition def) Want(string ini)
    {
        var def = ConstantsDefinition.Load(ini, true, OxygenMode.WidebandAfr);
        var w = new Dictionary<string, TuneValue>
        {
            ["reqFuel"] = new("reqFuel", ConstKind.Scalar, 1, "", [10.1], 1, 1, 2, "ms"),
            ["nCyl"] = new("nCyl", ConstKind.Bits, 1, "4", [], 1, 1, 0, ""),
            ["flag"] = new("flag", ConstKind.Bits, 1, "On", [], 1, 1, 0, ""),
            ["veMini"] = new("veMini", ConstKind.Array, 1, "", [40, 41, 42, 43, 44, 45], 2, 3, 0, "%"),
            ["tempUnits"] = new("tempUnits", ConstKind.Bits, 2, "Coolant/MAT Tables in °C", [], 1, 1, 0, ""),
            ["wue"] = new("wue", ConstKind.Array, 2, "", [180.5, 150, -12.5, 100], 4, 1, 1, "%"),
        };
        return (w, def);
    }

    static FakeEcu Ecu(ConstantsDefinition def, Dictionary<string, TuneValue> want)
    {
        var e = new FakeEcu(); var pages = TuneCodec.Encode(def, want);
        e.Sim.Pages[0x04] = pages[0]; e.Sim.Pages[0x05] = pages[1]; return e;
    }

    [Fact]
    public async Task Reads_every_page_verifies_checksums_decodes_and_saves_a_loadable_msq()
    {
        var ini = IniPath(_dir); var (want, def) = Want(ini); var ecu = Ecu(def, want);
        var ctl = new EcuController(new FakeFactory((_, _) => ecu)); var save = Path.Combine(_dir, "read.msq"); var prog = new List<TuneReadProgress>();
        var o = await ctl.ReadTuneAsync(new(ini, null, true, "x", _dir), save, new Progress<TuneReadProgress>(prog.Add), CancellationToken.None);
        Assert.True(o.Ok, o.Error);
        Assert.Equal(2, o.Result!.CrcVerified); Assert.Empty(o.Result.Warnings);
        var back = MsqValues.Load(save);
        Assert.Equal(10.1, back["reqFuel"].Numbers[0], 6); Assert.Equal("4", back["nCyl"].Text); Assert.Equal("On", back["flag"].Text);
        Assert.Equal([40.0, 41, 42, 43, 44, 45], back["veMini"].Numbers); Assert.Equal((2, 3), (back["veMini"].Rows, back["veMini"].Cols));
        Assert.Equal([180.5, 150, -12.5, 100], back["wue"].Numbers);
        Assert.Equal("MS3 Format 0592.13P", Tune.MsqInfo.Load(save).Signature);
        Assert.Equal(128, prog.Max(p => p.BytesDone));
        Assert.Empty(ecu.Sim.Forbidden);                                           // only 'r' and 'k' ever left the app
        Assert.All(ecu.Commands.Skip(2), c => Assert.Contains((char)c[0], "rk"));
    }

    [Fact]
    public async Task A_corrupted_page_is_retried_and_a_persistently_corrupt_one_is_refused()
    {
        var ini = IniPath(_dir); var (want, def) = Want(ini);
        var ecu = Ecu(def, want); ecu.Sim.CorruptPageReads = 1;                    // first read of page 1 is damaged; the retry is clean
        var ok = await new EcuController(new FakeFactory((_, _) => ecu)).ReadTuneAsync(new(ini, null, true, "x", _dir), Path.Combine(_dir, "a.msq"), null, CancellationToken.None);
        Assert.True(ok.Ok, ok.Error);

        var bad = Ecu(def, want); bad.Sim.CorruptPageReads = 100;
        var fail = await new EcuController(new FakeFactory((_, _) => bad)).ReadTuneAsync(new(ini, null, true, "x", _dir), Path.Combine(_dir, "b.msq"), null, CancellationToken.None);
        Assert.False(fail.Ok); Assert.Contains("checksum", fail.Error); Assert.False(File.Exists(Path.Combine(_dir, "b.msq")));
    }

    [Fact]
    public async Task Without_ecu_checksums_the_read_still_works_but_says_it_is_unverified()
    {
        var ini = IniPath(_dir); var (want, def) = Want(ini); var ecu = Ecu(def, want); ecu.Sim.CrcSupported = false;
        var o = await new EcuController(new FakeFactory((_, _) => ecu)) { }.ReadTuneAsync(new(ini, null, true, "x", _dir) { ReadTimeout = TimeSpan.FromMilliseconds(60) }, Path.Combine(_dir, "c.msq"), null, CancellationToken.None);
        Assert.True(o.Ok, o.Error); Assert.Equal(0, o.Result!.CrcVerified); Assert.Equal(2, o.Result.CrcUnavailable); Assert.NotEmpty(o.Result.Warnings);
    }

    [Fact]
    public async Task Demo_mode_and_a_missing_ini_are_refused_cleanly()
    {
        var ini = IniPath(_dir); var (want, def) = Want(ini); var ctl = new EcuController(new FakeFactory((_, _) => Ecu(def, want)));
        var d = await ctl.ReadTuneAsync(new(ini, null, true, "demo", _dir), Path.Combine(_dir, "d.msq"), null, CancellationToken.None);
        Assert.False(d.Ok); Assert.Contains("real ECU", d.Error);
        var m = await ctl.ReadTuneAsync(new(Path.Combine(_dir, "none.ini"), null, true, "x", _dir), Path.Combine(_dir, "e.msq"), null, CancellationToken.None);
        Assert.False(m.Ok); Assert.Contains("INI", m.Error);
    }

    [Fact]
    public async Task Only_read_commands_are_accepted_by_the_page_reader()
    {
        var s = new Ms3Session(new FakeEcu(), EcuDefinition.Parse(EngineTests.MiniIni.Split('\n'), true, OxygenMode.WidebandAfr));
        await Assert.ThrowsAsync<ArgumentException>(() => s.ReadPageAsync("w%2i%2o%2c%v", "\\$tsCanId\\x04", 16));
        await Assert.ThrowsAsync<ArgumentException>(() => s.ReadPageCrcAsync("b%2i", "\\$tsCanId\\x04"));
    }
}

public class RealTuneReadTests
{
    [Fact]
    public async Task RealTune_served_by_a_fake_ecu_is_read_back_identically_through_the_whole_pipeline()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null) return;
        var want = MsqValues.Load(msq);
        bool f = want["tempUnits"].Text.TrimEnd().EndsWith('F');
        var def = ConstantsDefinition.Load(ini, !f, OxygenMode.WidebandAfr);
        var pages = TuneCodec.Encode(def, want);
        var ecu = new FakeEcu();
        foreach (var (p, i) in def.Pages.Select((p, i) => (p, i))) ecu.Sim.Pages[Convert.ToByte(p.Identifier[^2..], 16)] = pages[i];
        var dir = Path.Combine(Path.GetTempPath(), "wmt-real-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            var save = Path.Combine(dir, "read.msq");
            var o = await new EcuController(new FakeFactory((_, _) => ecu)).ReadTuneAsync(new(ini, null, !f, "x", dir) { ReadTimeout = TimeSpan.FromSeconds(2) }, save, null, CancellationToken.None);
            Assert.True(o.Ok, o.Error);
            Assert.Equal(21, o.Result!.CrcVerified);
            var back = MsqValues.Load(save); int checkedN = 0;
            foreach (var c in def.Constants)
            {
                if (!want.TryGetValue(c.Name, out var w)) continue; var g = back[c.Name]; checkedN++;
                if (c.Kind == ConstKind.Bits) Assert.Equal(w.Text, g.Text); else Assert.Equal(w.Numbers.Length, g.Numbers.Length);
                if (c.Kind != ConstKind.Bits) for (int i = 0; i < w.Numbers.Length; i++) Assert.True(Math.Abs(w.Numbers[i] - g.Numbers[i]) <= 1e-5 * Math.Max(1, Math.Abs(w.Numbers[i])), $"{c.Name}[{i}] {w.Numbers[i]} vs {g.Numbers[i]}");
            }
            Assert.True(checkedN > 2000);
            Assert.Empty(ecu.Sim.Forbidden);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class TuneLibraryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wmt-lib-" + Guid.NewGuid().ToString("N"));
    public TuneLibraryTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    string MakeMsq(string name, string sig, double req, string flag, double[] ve)
    {
        var p = Path.Combine(_dir, name + ".msq");
        MsqWriter.Write(p, sig, "MS3 1.6.1", 1, "t", [
            new TuneValue("reqFuel", ConstKind.Scalar, 1, "", [req], 1, 1, 2, "ms"), new TuneValue("flag", ConstKind.Bits, 1, flag, [], 1, 1, 0, ""),
            new TuneValue("ve", ConstKind.Array, 1, "", ve, 2, 2, 1, "%")]);
        return p;
    }

    [Fact]
    public void Compare_reports_scalars_options_and_table_cells()
    {
        var a = MakeMsq("a", "S", 10.1, "Off", [50, 50, 50, 50]); var b = MakeMsq("b", "S", 9.8, "On", [50, 52.5, 50, 49]);
        var c = TuneLibrary.Compare(a, b).ToDictionary(x => x.Name, x => x.Summary);
        Assert.Equal("10.1 → 9.8", c["reqFuel"]); Assert.Equal("Off → On", c["flag"]); Assert.Contains("2 of 4 cells", c["ve"]); Assert.Contains("2.5", c["ve"]);
        Assert.Empty(TuneLibrary.Compare(a, a));
    }

    [Fact]
    public void Library_keeps_every_version_and_only_switches_to_a_matching_one()
    {
        var store = new VehicleStore(Path.Combine(_dir, "veh")); var lib = new TuneLibrary(store);
        var v = store.Active;
        using (var ini = new MemoryStream(System.Text.Encoding.Latin1.GetBytes(EngineTests.MiniIni))) v = store.ImportIni(v, ini, true);
        var good = lib.Add(v, MakeMsq("g", v.Signature, 10, "Off", [1, 2, 3, 4]), "Base tune", TuneSource.ReadFromEcu);
        var other = lib.Add(v, MakeMsq("o", "MS3 Format 9999", 10, "Off", [1, 2, 3, 4]), "", TuneSource.Imported);
        Assert.Equal(2, lib.List(v).Count); Assert.Equal("Imported", other.Label);
        v = lib.MakeCurrent(v, good); Assert.True(store.HasMsq(v));
        Assert.Throws<InvalidDataException>(() => lib.MakeCurrent(v, other));            // different firmware: refused
        lib.Delete(v, good); Assert.Single(lib.List(v)); Assert.False(File.Exists(lib.PathOf(v, good)));
        File.WriteAllText(Path.Combine(_dir, "junk.msq"), "not xml");
        Assert.ThrowsAny<Exception>(() => lib.Add(v, Path.Combine(_dir, "junk.msq"), "x", TuneSource.Imported));
        Assert.Single(lib.List(v));
    }
}

public class StarterTuneTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wmt-st-" + Guid.NewGuid().ToString("N"));
    public StarterTuneTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    string Base()
    {
        var p = Path.Combine(_dir, "base.msq");
        MsqWriter.Write(p, "S", "MS3 1.6.1", 1, "t", [
            new TuneValue("reqFuel", ConstKind.Scalar, 1, "", [8.0], 1, 1, 2, "ms"), new TuneValue("stoich", ConstKind.Scalar, 1, "", [14.7], 1, 1, 1, "AFR"),
            new TuneValue("nCylinders", ConstKind.Bits, 1, "6", [], 1, 1, 0, ""), new TuneValue("nInjectors", ConstKind.Bits, 1, "6", [], 1, 1, 0, ""),
            new TuneValue("twoStroke", ConstKind.Bits, 1, "Four-stroke", [], 1, 1, 0, ""), new TuneValue("engineType", ConstKind.Bits, 1, "Even fire", [], 1, 1, 0, ""),
            new TuneValue("veTable1", ConstKind.Array, 1, "", [50, 60, 70, 80], 2, 2, 1, "%")]);
        return p;
    }

    [Fact]
    public void Required_fuel_is_physically_sensible_and_scales_the_right_way()
    {
        var miata = new CarSpec { Cylinders = 4, DisplacementLiters = 1.8, InjectorCcPerMin = 252 }.RequiredFuelMs();
        Assert.InRange(miata, 10.5, 13);                                   // ~11.7 ms by hand calculation
        Assert.True(new CarSpec { Cylinders = 4, DisplacementLiters = 1.8, InjectorCcPerMin = 504 }.RequiredFuelMs() < miata * 0.51);   // double the injector, half the time
        Assert.True(new CarSpec { Cylinders = 4, DisplacementLiters = 1.8, InjectorCcPerMin = 252, Fuel = FuelType.E85 }.RequiredFuelMs() > miata * 1.3);   // E85 needs far more fuel
    }

    [Fact]
    public void Plan_lists_only_real_differences_and_apply_changes_nothing_else()
    {
        var path = Base(); var tune = TuneFile.Load(path);
        var plan = StarterTune.Plan(tune, new CarSpec { Cylinders = 4, DisplacementLiters = 1.8, InjectorCcPerMin = 252, OddFire = false });
        var names = plan.Changes.Select(c => c.Setting).ToHashSet();
        Assert.Contains("nCylinders", names); Assert.Contains("reqFuel", names); Assert.DoesNotContain("twoStroke", names);   // already four-stroke
        Assert.Contains(plan.Warnings, w => w.Contains("Verify"));
        StarterTune.Apply(tune, plan);
        var outP = Path.Combine(_dir, "out.msq"); tune.SaveAs(outP);
        var a = MsqValues.Load(path); var b = MsqValues.Load(outP);
        Assert.Equal("4", b["nCylinders"].Text); Assert.Equal("4", b["nInjectors"].Text); Assert.InRange(b["reqFuel"].Numbers[0], 10.5, 13);
        Assert.Equal(a["veTable1"].Numbers, b["veTable1"].Numbers);          // tables untouched
        Assert.Equal(a["stoich"].Numbers, b["stoich"].Numbers);
        Assert.Equal(1, MsqValues.Load(path)["nCylinders"].Text == "6" ? 1 : 0);   // the base file itself was not modified
    }

    [Fact]
    public void Unknown_settings_are_reported_not_invented_and_bad_specs_are_refused()
    {
        var p = Path.Combine(_dir, "tiny.msq");
        MsqWriter.Write(p, "S", "x", 1, "t", [new TuneValue("reqFuel", ConstKind.Scalar, 1, "", [8.0], 1, 1, 2, "ms")]);
        var plan = StarterTune.Plan(TuneFile.Load(p), new CarSpec());
        Assert.Contains(plan.NotApplicable, n => n.StartsWith("nCylinders")); Assert.Single(plan.Changes);
        Assert.Throws<ArgumentException>(() => StarterTune.Plan(TuneFile.Load(p), new CarSpec { Cylinders = 40 }));
    }

    [Fact]
    public void Car_options_persist_with_the_project()
    {
        var s = new VehicleStore(Path.Combine(_dir, "veh"));
        var v = s.Create("Miata", new VehicleProfile { Car = new CarSpec { Make = "Mazda", Model = "MX-5", Year = 2002, DisplacementLiters = 1.8, InjectorCcPerMin = 252, Fuel = FuelType.E10 } });
        var back = new VehicleStore(Path.Combine(_dir, "veh")).All.Single(x => x.Id == v.Id).Car;
        Assert.Equal(("Mazda", 1.8, FuelType.E10), (back.Make, back.DisplacementLiters, back.Fuel));
        Assert.Throws<ArgumentException>(() => s.Create("Bad", new VehicleProfile { Car = new CarSpec { InjectorCcPerMin = 5 } }));
    }

    [Fact]
    public void A_new_project_can_start_from_a_copy_of_another_projects_files()
    {
        var s = new VehicleStore(Path.Combine(_dir, "v2")); var a = s.Active;
        using (var ini = new MemoryStream(System.Text.Encoding.Latin1.GetBytes(EngineTests.MiniIni))) a = s.ImportIni(a, ini, true);
        File.Copy(Base(), s.MsqPath(a), true);
        var b = s.CopyFiles(a, s.Create("Second car"));
        Assert.True(s.HasIni(b) && s.HasMsq(b)); Assert.Equal(a.Signature, b.Signature);
        File.WriteAllText(s.MsqPath(b), "changed"); Assert.NotEqual("changed", File.ReadAllText(s.MsqPath(a)));   // independent copies
    }

    [Fact]
    public void RealTune_starter_changes_only_the_planned_settings()
    {
        var ini = Environment.GetEnvironmentVariable("WMT_INI"); var msq = Environment.GetEnvironmentVariable("WMT_MSQ");
        if (ini == null || msq == null) return;
        var tune = TuneFile.Load(msq);
        var plan = StarterTune.Plan(tune, new CarSpec { Cylinders = 4, DisplacementLiters = 1.8, InjectorCcPerMin = 440 });
        StarterTune.Apply(tune, plan);
        var outP = Path.Combine(_dir, "real.msq"); tune.SaveAs(outP);
        var diff = TuneLibrary.Compare(msq, outP).Select(c => c.Name).ToHashSet();
        Assert.Subset(plan.Changes.Select(c => c.Setting).ToHashSet(), diff);   // nothing changed that wasn't in the plan
        Assert.Contains("reqFuel", diff);
    }
}
