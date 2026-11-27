using System.IO;
using TubeCadCam.Cad;
using TubeCadCam.Infrastructure;
using TubeCadCam.Presentation;
using TubeCadCam.Step.Windows;
using Xunit.Abstractions;

namespace TubeCadCam.Host.Wpf.Tests;

public sealed class RequiresStepFilesAttribute : FactAttribute
{
    public RequiresStepFilesAttribute()
    {
        if (!Directory.Exists(Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")))
            Skip = "TUBECAD_STEP_DIR fehlt oder ist nicht erreichbar.";
    }
}

public sealed class StepImportTests(ITestOutputHelper output)
{
    [RequiresStepFiles]
    public async Task Reference_files_import_render_and_survive_save_reload()
    {
        string root = Environment.GetEnvironmentVariable("TUBECAD_STEP_DIR")!;
        string[] files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Where(p => Path.GetExtension(p).Equals(".step", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(p).Equals(".stp", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.NotEmpty(files);
        var importer = new OpenCascadeStepImporter();
        foreach (string file in files)
        {
            using var stream = File.OpenRead(file);
            var result = await importer.ImportAsync(stream);
            Assert.True(result.IsSuccess, Path.GetFileName(file) + ": " + string.Join("; ", result.Issues.Select(i => i.Message)));
            var model = result.Value;
            Assert.NotNull(model.ImportedBody);
            Assert.True(model.ImportedBody.Mesh.TriangleCount > 0);
            double volumeError = Math.Abs(model.ImportedBody.Mesh.SignedVolume() - model.ImportedBody.VolumeMm3) / model.ImportedBody.VolumeMm3;
            output.WriteLine($"VOLUME {Path.GetFileName(file)} analytic={model.ImportedBody.VolumeMm3} mesh={model.ImportedBody.Mesh.SignedVolume()} topology={TubeCadCam.Geometry.MeshTopology.Analyze(model.ImportedBody.Mesh)}");
            Assert.True(volumeError < 0.01, $"{file}: Volumenabweichung {volumeError:P2}");
            var scene = TubeSceneBuilder.Build(model);
            Assert.True(scene.IsSuccess);
            Assert.Equal(model.ImportedBody.Mesh.TriangleCount, scene.Value.Body.TriangleCount);
            string saved = Path.Combine(Path.GetTempPath(), "tubecad-step-test-" + Guid.NewGuid() + ".json");
            try
            {
                var store = new JsonModelDocumentStore();
                Assert.True((await store.SaveAsync(saved, model)).IsSuccess);
                var loaded = await store.LoadAsync(saved);
                Assert.True(loaded.IsSuccess);
                Assert.NotNull(loaded.Value.ImportedBody);
                Assert.Equal(model.ImportedBody.Mesh.TriangleCount, loaded.Value.ImportedBody.Mesh.TriangleCount);
                var vm = new MainViewModel(store, null, null, importer);
                await vm.OpenPathAsync(file);
                Assert.NotNull(vm.Model?.ImportedBody);
                Assert.NotNull(vm.Scene);
                Assert.Equal(scene.Value.Body.TriangleCount, vm.Scene.Body.TriangleCount);
                vm.Name = "Umbenannt";
                Assert.NotNull(vm.Model?.ImportedBody);
                vm.NewDocument();
                Assert.Null(vm.Model?.ImportedBody);
            }
            finally { File.Delete(saved); }
            output.WriteLine($"{Path.GetFileName(file)}: {model.ImportedBody.Mesh.TriangleCount} Dreiecke, Volumenfehler {volumeError:P3}, Länge {model.Part.LengthMm:0.###} mm");
        }
    }
}
