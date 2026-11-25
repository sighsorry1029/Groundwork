param([Parameter(Mandatory)][string]$UnityEditor)
$ErrorActionPreference = 'Stop'
$project = Join-Path ([IO.Path]::GetTempPath()) ('gw-soil-shader-' + [guid]::NewGuid().ToString('N'))
$out = Join-Path $PSScriptRoot '../../Resources/Shaders'
New-Item -ItemType Directory -Path "$project/Assets/Editor","$project/Packages",$out -Force | Out-Null
[IO.File]::WriteAllText("$project/Packages/manifest.json", '{"dependencies":{}}')
Copy-Item -LiteralPath "$PSScriptRoot/CuisineSoil.shader","$PSScriptRoot/CuisineSoil.shader.meta" -Destination "$project/Assets"
@'
using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
public static class BuildCuisineShader
{
    public static void Run()
    {
        var target = EditorUserBuildSettings.activeBuildTarget;
        var apis = target == BuildTarget.StandaloneWindows64
            ? new[] { GraphicsDeviceType.Direct3D11, GraphicsDeviceType.Vulkan } : new[] { GraphicsDeviceType.Vulkan };
        PlayerSettings.SetUseDefaultGraphicsAPIs(target, false);
        PlayerSettings.SetGraphicsAPIs(target, apis);
        // This empty authoring project has no scenes from which to infer Valheim's fog modes.
        var graphics = new SerializedObject(GraphicsSettings.GetGraphicsSettings());
        graphics.FindProperty("m_FogStripping").intValue = 1;
        foreach (string mode in new[] { "Linear", "Exp", "Exp2" })
            graphics.FindProperty("m_FogKeep" + mode).boolValue = true;
        graphics.ApplyModifiedPropertiesWithoutUndo();
        AssetDatabase.SaveAssets();
        var path = "Assets/CuisineSoil.shader";
        var spec = new AssetBundleBuild { assetBundleName = "cuisinesoil", assetNames = new[] { path } };
        var dir = Path.Combine(Directory.GetCurrentDirectory(), target.ToString());
        Directory.CreateDirectory(dir);
        var manifest = BuildPipeline.BuildAssetBundles(dir, new[] { spec }, BuildAssetBundleOptions.ChunkBasedCompression, target);
        var errors = ShaderUtil.GetShaderMessages(AssetDatabase.LoadAssetAtPath<Shader>(path))
            .Where(e => e.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error).ToArray();
        if (!manifest || errors.Length != 0) throw new Exception("Soil shader build failed: " + string.Join("\n", errors.Select(e => e.message)));
    }
}
'@ | Set-Content -LiteralPath "$project/Assets/Editor/BuildCuisineShader.cs" -Encoding utf8
foreach ($target in @('StandaloneWindows64','StandaloneLinux64')) {
    $arg = if ($target -eq 'StandaloneWindows64') { 'Win64' } else { 'Linux64' }
    $log = "$project/$target.log"
    $process = Start-Process -FilePath $UnityEditor -ArgumentList "-batchmode -nographics -quit -projectPath `"$project`" -buildTarget $arg -executeMethod BuildCuisineShader.Run -logFile `"$log`"" -WindowStyle Hidden -PassThru -Wait
    if ($process.ExitCode -ne 0 -or !(Test-Path -LiteralPath "$project/$target/cuisinesoil")) { throw "Shader build failed. See $log" }
}
foreach ($target in @('StandaloneWindows64','StandaloneLinux64')) {
    Copy-Item -LiteralPath "$project/$target/cuisinesoil" -Destination "$out/$target.bundle" -Force
}
