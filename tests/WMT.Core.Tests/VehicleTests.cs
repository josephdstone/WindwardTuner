using WMT.Core.Vehicles;
using Xunit;

namespace WMT.Core.Tests;

public class VehicleTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "wmt-veh-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }
    static MemoryStream Ms(string s) => new(System.Text.Encoding.Latin1.GetBytes(s));
    static string Msq(string sig) => $"<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><msq xmlns=\"http://www.msefi.com/:msq\"><versionInfo signature=\"{sig}\" firmwareInfo=\"x\"/><page><constant name=\"egonum\">1</constant></page></msq>";
    static string Ini(string sig) => EngineTests.MiniIni.Replace("MS3 Format 0592.13P", sig);

    [Fact]
    public void A_new_store_has_one_default_vehicle_and_persists_changes()
    {
        var s = new VehicleStore(_dir);
        Assert.Single(s.All);
        var nb = s.Update(s.Active with { Name = "NB Miata", Redline = 7000, Target = "MS-BLE" });
        var again = new VehicleStore(_dir);
        Assert.Equal(("NB Miata", 7000, "MS-BLE"), (again.Active.Name, again.Active.Redline, again.Active.Target));
        Assert.Equal(nb.Id, again.Active.Id);
    }

    [Fact]
    public void Vehicles_have_separate_files_and_switching_changes_the_active_one()
    {
        var s = new VehicleStore(_dir);
        var a = s.Active; var b = s.Create("Truck");
        Assert.NotEqual(s.IniPath(a), s.IniPath(b)); Assert.Equal(b.Id, s.Active.Id);
        s.SetActive(a.Id); Assert.Equal(a.Id, s.Active.Id);
        Assert.Throws<ArgumentException>(() => s.SetActive("nope"));
    }

    [Fact]
    public void Invalid_settings_are_rejected_before_they_can_produce_misleading_gauges()
    {
        var s = new VehicleStore(_dir);
        Assert.Throws<ArgumentException>(() => s.Update(s.Active with { Redline = 9000, RpmMax = 8000 }));
        Assert.Throws<ArgumentException>(() => s.Update(s.Active with { Name = "  " }));
        Assert.Throws<ArgumentException>(() => s.Create(""));
    }

    [Fact]
    public void Import_checks_that_ini_and_tune_belong_together()
    {
        var s = new VehicleStore(_dir); var v = s.Active;
        v = s.ImportIni(v, Ms(Ini("MS3 Format 0592.13P")), true);
        Assert.Equal("MS3 Format 0592.13P", v.Signature);
        Assert.Throws<InvalidDataException>(() => s.ImportMsq(v, Ms(Msq("MS3 Format 9999"))));
        Assert.False(s.HasMsq(v));                                           // the rejected file left nothing behind
        v = s.ImportMsq(v, Ms(Msq("MS3 Format 0592.13P"))); Assert.True(s.HasMsq(v));
        Assert.Throws<InvalidDataException>(() => s.ImportIni(v, Ms(Ini("MS3 Format 1111")), true));
        Assert.Contains("0592", File.ReadAllText(s.IniPath(v)));             // the good INI was not replaced
    }

    [Fact]
    public void An_unparseable_ini_does_not_replace_a_working_one()
    {
        var s = new VehicleStore(_dir); var v = s.ImportIni(s.Active, Ms(Ini("MS3 Format 0592.13P")), true);
        var before = File.ReadAllText(s.IniPath(v));
        Assert.ThrowsAny<Exception>(() => s.ImportIni(v, Ms("this is not an ini\n#if\n"), true));
        Assert.Equal(before, File.ReadAllText(s.IniPath(v)));
    }

    [Fact]
    public void Duplicate_copies_files_and_delete_removes_only_that_vehicles_folder()
    {
        var s = new VehicleStore(_dir); var v = s.ImportIni(s.Active, Ms(Ini("MS3 Format 0592.13P")), true);
        var d = s.Duplicate(v.Id);
        Assert.True(s.HasIni(d)); Assert.Equal(v.Signature, d.Signature); Assert.NotEqual(v.Id, d.Id);
        s.Delete(d.Id);
        Assert.False(Directory.Exists(Path.GetDirectoryName(s.IniPath(d))!)); Assert.True(s.HasIni(v));
        Assert.Equal(v.Id, s.Active.Id);
    }

    [Fact]
    public void Deleting_the_last_vehicle_leaves_a_fresh_default_and_a_corrupt_file_is_kept_not_lost()
    {
        var s = new VehicleStore(_dir); s.Delete(s.Active.Id); Assert.Single(s.All);
        File.WriteAllText(Path.Combine(_dir, "vehicles.json"), "{ not json");
        var s2 = new VehicleStore(_dir);
        Assert.Single(s2.All); Assert.Single(Directory.GetFiles(_dir, "vehicles.json.corrupt-*"));
    }

    [Fact]
    public void Vehicle_gauge_limits_flow_into_the_dashboard_options()
    {
        var o = new VehicleProfile { RpmMax = 9000, Redline = 8200, MapMaxKpa = 300, Celsius = false }.Dashboard;
        Assert.Equal((9000.0, 8200.0, 300.0, false), (o.RpmMax, o.Redline, o.MapMaxKpa, o.Celsius));
    }
}
