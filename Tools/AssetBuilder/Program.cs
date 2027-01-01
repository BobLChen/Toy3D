using Toy3D.Assets;
using Toy3D.Assets.Build;

try
{
    switch (args)
    {
        case ["--merge", var ancestor, var local, var incoming, var destination]:
            var plan = SceneMerge.FromFiles(ancestor, local, incoming, destination);
            if (plan.Conflicts.Count != 0)
            {
                foreach (var item in plan.Conflicts)
                    Console.Error.WriteLine($"Conflict · {item.Id} · {item.Type}.{item.Field}");
                Environment.ExitCode = 2;
                return;
            }
            ProjectPaths.WriteAtomic(destination, plan.Resolve(), overwrite: false);
            Console.WriteLine($"Merged {Path.GetFileName(destination)}");
            return;
        case ["--retarget", var projectPath, var rig, var take, var targetRig, var path, .. var motion] when motion.Length <= 2:
            float scale = 1;
            if (motion.Length == 2 && !float.TryParse(motion[1], System.Globalization.CultureInfo.InvariantCulture, out scale))
                throw new InvalidDataException("Expected a motion scale.");
            var animation = AnimationRetargeter.Export(new ProjectPaths(projectPath), rig, take, targetRig, path,
                motion.FirstOrDefault(), scale);
            Console.WriteLine($"Retargeted {animation.Path} · {animation.Id}");
            return;
        case ["--check-library", var checkProject]:
            var damaged = new ProjectBuilder(new ProjectPaths(checkProject)).CheckLibrary();
            foreach (var item in damaged) Console.Error.WriteLine($"Missing or damaged artifact for '{item.Path}'.");
            Console.WriteLine($"Library check · {damaged.Length} damaged");
            if (damaged.Length != 0) Environment.ExitCode = 2;
            return;
        case ["--repair-library", var repairProject]:
            var repaired = new ProjectBuilder(new ProjectPaths(repairProject)).RepairLibrary();
            Console.WriteLine($"Library verified · {repaired.Built} built · {repaired.Reused} reused");
            return;
        case ["--publish", var game, var output, .. var options]:
            if (options is not ([] or ["--ready-to-run"]))
                throw new ArgumentException("Usage: --publish <project> <new directory> [--ready-to-run]");
            Console.WriteLine(await new ProjectBuilder(new ProjectPaths(game))
                .PublishWindowsAsync(output, default, readyToRun: options.Length != 0));
            return;
        case ["--verify", var folder]:
            Console.WriteLine($"Verified {GameRelease.Verify(folder)}");
            return;
        case ["--zip", var source, var archive]:
            GameRelease.Archive(source, archive);
            Console.WriteLine($"Created {archive}");
            return;
        case ["--msix", var build, var package, var identity, var publisher, var version, .. var sign] when sign.Length <= 1:
            await GameRelease.MsixAsync(build, package, identity, publisher, version, sign.SingleOrDefault());
            Console.WriteLine(sign.Length == 0 ? $"Unsigned package for inspection: {package}" : $"Signed and verified {package}");
            return;
        case ["--patch", var previous, var next, var patch]:
            Console.WriteLine($"Wrote {GameRelease.CreatePatch(previous, next, patch)} changed files to {patch}");
            return;
        case ["--apply", var current, var update, var destination]:
            Console.WriteLine($"Updated {GameRelease.ApplyPatch(current, update, destination)}");
            return;
    }
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
{
    Console.Error.WriteLine(error.Message);
    Environment.ExitCode = 1;
    return;
}

if (args is ["--new", var directory])
{
    var project = StarterProject.Create(directory);
    Console.WriteLine($"Created {project.Root}");
    return;
}
if (args is ["--import", var target, _, ..])
{
    var builder = new ProjectBuilder(new ProjectPaths(target));
    foreach (var file in args.Skip(2))
    {
        var asset = builder.Import(file);
        Console.WriteLine($"Imported {asset.Path} · {asset.Id} · {asset.Dependencies.Length} dependencies");
    }
    return;
}
if (args is not [var root]) throw new ArgumentException("Usage: Toy3D.AssetBuilder [--new] <project> | --import <project> <file> ... | --retarget <project> <source.fbx> <take> <target.fbx> <new.anim> [motionJoint [scale]] | --merge <base> <local> <incoming> <new scene or prefab> | --publish <project> <new directory> [--ready-to-run] | --check-library <project> | --repair-library <project> | --verify <build> | --zip <build> <new archive.zip> | --msix <build> <new.msix> <identity> <publisher> <version> [thumbprint] | --patch <old> <new> <changes> | --apply <old> <changes> <new directory>");
var result = new ProjectBuilder(new ProjectPaths(root)).Build();
Console.WriteLine($"Assets · {result.Built} built · {result.Reused} reused");
