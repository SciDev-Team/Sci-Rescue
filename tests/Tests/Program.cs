using SciRescue.Tests;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var corpus = args.Length > 0 ? args[0] : "";
var only = args.Length > 1 ? args[1] : "";

void Run(string name, Action body)
{
    if (only.Length == 0 || name.Contains(only, StringComparison.OrdinalIgnoreCase)) Check.Group(name, body);
}

Run("Coverage map", CoreTests.CoverageMap);
Run("exFAT", VolumeTests.ExFat);
Run("NTFS", VolumeTests.Ntfs);
Run("Camera names", VolumeTests.CameraNames);
Run("Data first, starting from the end", RescueTests.DataFirst);
Run("Broken volumes do not break the scan", FuzzTests.BrokenVolumes);
Run("Half a million files", FuzzTests.ManyFiles);
Run("Drive list", DeviceTests.Listing);
Run("Pulling a real device out and back in", DeviceTests.PullAndReplug);
if (Directory.Exists(corpus))
{
    foreach (var image in Directory.GetFiles(Path.Combine(corpus, ".."), "fat*.img")) Run(Path.GetFileName(image) + " written by the Linux kernel", () => VolumeTests.Fat(image, Path.ChangeExtension(image, ".tsv")));
    Run("Carving real files", () => CarvingTests.RealFiles(corpus));
    Run("Drive that drops out and has bad sectors", () => RescueTests.FailingDrive(corpus));
    Run("Stop and continue", () => RescueTests.StopAndContinue(corpus));
    Run("Saving files", () => RescueTests.Saving(corpus));
    Run("Looking inside videos and archives", () => RescueTests.VideoFrames(corpus));
    Run("Damaged files are not called good", () => CarvingTests.Damaged(corpus));
}
return Check.Summary();
