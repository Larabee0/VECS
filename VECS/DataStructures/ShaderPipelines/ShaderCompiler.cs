#define PARALLEL_SHADER_COMPILER
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Hexa.NET.Shaderc;
using System.Runtime.InteropServices;
using Vortice.Vulkan;
using System.Text;
using VECS.LowLevel;

namespace VECS
{
    public class ShaderCompiler
    {
        private static readonly ConcurrentQueue<string> _recompileQueue = [];

        public static string ShaderFilePath => Path.Combine(Asset.AssetsPath, "Shaders");
        private static readonly string UP_DIR_PATTERN = ".." + Path.DirectorySeparatorChar;
        private static readonly byte[] ENTRY_POINT_BYTES = Encoding.UTF8.GetBytes("main");
        public static readonly string[] _compileTags = [".frag", ".vert", ".comp",".geom", ".mesh", ".task"];
        public static readonly string[] _shadeSrcTags = [.._compileTags, ".glsl"];
        private static readonly ConcurrentDictionary<string, ShaderFile> _cachedShaderFiles = [];
        private static readonly ConcurrentDictionary<int, ThreadCompiler> _threadCompilers = [];

        private static ShadercShaderKind GetShaderKindFromFileExtention(string filePath)
        {
            var extention = Path.GetExtension(filePath);
            extention = extention.ToLower();
            
            return extention switch
            {
                
                ".frag" => ShadercShaderKind.GlslFragmentShader,
                ".vert" => ShadercShaderKind.GlslVertexShader,
                ".comp" => ShadercShaderKind.GlslComputeShader,
                ".mesh" => ShadercShaderKind.GlslMeshShader,
                ".task" => ShadercShaderKind.GlslTaskShader,
                ".geom" => ShadercShaderKind.GlslGeometryShader,
                ".glsl" => ShadercShaderKind.GlslVertexShader,
                _=> throw new NotSupportedException()
            };
        }

        private static ShadercSourceLanguage GetShadingLanguage(string filePath)
        {
            return filePath.Contains("hlsl", StringComparison.CurrentCultureIgnoreCase) ? ShadercSourceLanguage.Hlsl : ShadercSourceLanguage.Glsl;
        }

        public static bool IsShaderLibrary(string filePath)
        {
            return Path.GetExtension(filePath) == ".glsl";
        }

        public static void LoadAllShaders()
        {
            Console.WriteLine("Loading Un-Compiled Shader Files..");
            var loadSw = Stopwatch.StartNew();
            var dir = new DirectoryInfo(ShaderFilePath);
            var shaderFiles = new List<FileInfo>(dir.GetFiles("",SearchOption.AllDirectories));
            

            for (int i = shaderFiles.Count - 1; i >= 0; i--)
            {
                if (!_shadeSrcTags.Contains(shaderFiles[i].Extension))
                {
                    shaderFiles.RemoveAt(i);
                }
            }
            var compileFiles =  new List<FileInfo>(shaderFiles);

            for (int i = compileFiles.Count - 1; i >= 0; i--)
            {
                if (!_compileTags.Contains(compileFiles[i].Extension))
                {
                    compileFiles.RemoveAt(i);
                }
            }

            ShaderModule[] shaderModules = new ShaderModule[compileFiles.Count];
#if PARALLEL_SHADER_COMPILER
            Application.ParallelForWaitNow(shaderFiles.Count, (i) =>
            {
                LoadOrGetFile(shaderFiles[i].FullName);
            });
            loadSw.Stop();
            Stopwatch compileSw = Stopwatch.StartNew();
            Application.ParallelForWaitNow(shaderModules.Length, (i) =>
            {
                shaderModules[i] = Compile(compileFiles[i].FullName);
            });
#else
            for (int i = 0; i < shaderFiles.Count; i++)
            {
                LoadOrGetFile(shaderFiles[i].FullName);
            }
            loadSw.Stop();
            Stopwatch compileSw = Stopwatch.StartNew();
            for (int i = 0; i < shaderModules.Length; i++)
            {
                shaderModules[i] = Compile(compileFiles[i].FullName);
            }
#endif
            for (int i = 0; i < shaderModules.Length; i++)
            {
                if (shaderModules[i] == null || shaderModules[i].IsDisposed) continue;
                AssetDataBase<ShaderModule>.Add(shaderModules[i]);
            }

            foreach (var item in _threadCompilers)
            {
                item.Value.Dispose();
            }
            _threadCompilers.Clear();

            Console.WriteLine("{0} Shader Source files loaded in {3}ms | Compiled {2} Modules in {1}ms", _cachedShaderFiles.Count, compileSw.ElapsedMilliseconds, AssetDataBase<ShaderModule>.AssetCount, loadSw.ElapsedMilliseconds);
        }


        private class ThreadCompiler : IDisposable
        {
            public ShadercCompiler Compiler;
            public ShadercCompileOptions Options;

            public unsafe ThreadCompiler()
            {
                Compiler = Shaderc.CompilerInitialize();
                Options = Shaderc.CompileOptionsInitialize();

#if DEBUG
                Options.SetOptimizationLevel(ShadercOptimizationLevel.Zero);
#else
                Options.SetOptimizationLevel(ShadercOptimizationLevel.Performance);
#endif
                Options.SetTargetEnv(ShadercTargetEnv.Vulkan, (uint)ShadercEnvVersion.Vulkan13);
                Options.SetNanClamp(true);
                Options.SetHlslOffsets(true);
                Options.SetTargetSpirv(ShadercSpirvVersion.Version16);
                Options.SetGenerateDebugInfo();
                Options.SetIncludeCallbacks(IncludeResolve, IncludeRelease, null);
            }

            public void SetShadingLanauge(ShadercSourceLanguage shadingLanguage)
            {
                Options.SetSourceLanguage(shadingLanguage);
            }

            public void Dispose()
            {
                Compiler.Release();
                Options.Release();
            }
        }

        public static ShaderModule Compile(string filePath)
        {
            var kind = GetShaderKindFromFileExtention(filePath);
            if (!GraphicsDevice.MeshShading && (kind == ShadercShaderKind.GlslMeshShader || kind == ShadercShaderKind.GlslTaskShader))
            {
                return null;
            }

            var file = LoadOrGetFile(filePath);
            if (file == null)
            {
                return null;
            }
            if (!_threadCompilers.TryGetValue(Environment.CurrentManagedThreadId, out var threadCompiler))
            {
                _threadCompilers.TryAdd(Environment.CurrentManagedThreadId, threadCompiler = new());
            }

            var result = file.Compile(threadCompiler);

            /*
            CompilerOptions options = new()
            {
                TargetEnv = TargetEnvironmentVersion.Vulkan_1_3,
                NaNClamp = true,
                HlslOffsets = true,

                SourceLanguage = GetShadingLanguage(filePath),
                TargetSpv = SpirVVersion.Version_1_6,


#if DEBUG
                OptimizationLevel = OptimizationLevel.Zero,
                GeneratedDebug = true,
#else
                OptimizationLevel = OptimizationLevel.Performance,
                GeneratedDebug= true,
#endif

                ShaderStage = GetShaderKindFromFileExtention(filePath)
            };
            */

            switch (result.GetCompilationStatus())
            {
                case ShadercCompilationStatus.Success:
                    if (result.GetNumWarnings() > 0)
                    {
                        Console.WriteLine("Compiled shader \"{0}\" with {2} warnings \n{1}", Path.GetFileName(filePath), result.GetErrorMessageS(), result.GetNumWarnings());
                    }

                    var fileName = Path.GetFileName(filePath);

                    var existingModule = AssetDataBase<ShaderModule>.GetNamedSilentFail(fileName);

                    if (existingModule == null)
                    {
                        ShaderModuleMetaFile metaFile;


                        if (AssetMetaFile.MetaFileExists(filePath))
                        {
                            metaFile = AssetMetaFile.TryLoad<ShaderModuleMetaFile>(filePath);
                        }
                        else
                        {
                            metaFile = new(filePath, null);
                            metaFile.SaveMetaFile();
                        }

                        ShaderModule module = new(fileName, CloneResult(result))
                        {
                            MetaFile = metaFile
                        };

                        result.Release();

                        metaFile.TargetInstance = module;
                        return module;
                    }
                    else
                    {
                        existingModule.ReplaceShader(CloneResult(result));
                    }

                    break;
                default:
                    Console.WriteLine("Failed to compile shader \"{0}\" with {2} errors and {3} warnings \n{1}", Path.GetFileName(filePath), result.GetErrorMessageS(), result.GetNumErrors(), result.GetNumWarnings());
                    Debugger.Break();
                    break;
            }
            result.Release();
            return null;
        }
        private static unsafe ShadercIncludeResult* IncludeResolve(void* userData, byte* reqSrc, int type, byte* reqeeSrc, nuint incDepth)
        {
            string incFile = null;
            var nullParentStr = new VkUtf8String(reqeeSrc);
            var parentStr = nullParentStr.ToString();

            var parentDir = new FileInfo(parentStr).Directory.FullName;

            switch (type)
            {
                case 0: // relative
                    {
                        var nullTerminatedStr = new VkUtf8String(reqSrc);
                        var relaPath = nullTerminatedStr.ToString();
                        relaPath = relaPath.Replace('/', Path.DirectorySeparatorChar);
                        var workingPath = new DirectoryInfo(parentDir);
                        while (relaPath.StartsWith(UP_DIR_PATTERN))
                        {
                            workingPath = workingPath.Parent;
                            relaPath = relaPath[3..];
                        }
                        incFile = Path.Combine(workingPath.FullName, relaPath);

                    }

                    break;
                case 1: // standard ???
                    {
                        throw new NotImplementedException();
                    }
            }
            var file = GetShaderFile(incFile);
            Debug.Assert(file != null);
            file.Users.TryAdd(parentStr, 0);
            var ptr = (ShadercIncludeResult*)NativeMemory.AllocZeroed((uint)sizeof(ShadercIncludeResult));
            fixed (byte* pData = file.ShaderBytes)
            {
                ptr->Content = pData;
            }
            ptr->ContentLength = (uint)file.ShaderBytes.Length;
            fixed (byte* pPath = file.PathBytes)
            {
                ptr->SourceName = pPath;
            }
            ptr->SourceNameLength = (uint)file.PathBytes.Length;
            ptr->UserData = userData;
            return ptr;
        }

        private static unsafe void IncludeRelease(void* userData, ShadercIncludeResult* result)
        {
            NativeMemory.Free(result);
        }

        private static ShaderFile LoadOrGetFile(string filePath)
        {
            var kind = GetShaderKindFromFileExtention(filePath);
            if (!GraphicsDevice.MeshShading && (kind == ShadercShaderKind.GlslMeshShader || kind == ShadercShaderKind.GlslTaskShader))
            {
                return null;
            }
            if (!_cachedShaderFiles.TryGetValue(filePath, out var file))
            {
                file = new(filePath);
                if (file.Exists)
                {
                    _cachedShaderFiles[filePath] = file;
                }
                else
                {
                    file = null;
                }
                
            }
            return file;
        }

        private static ShaderFile GetShaderFile(string filePath)
        {
            _cachedShaderFiles.TryGetValue(filePath, out var file);
            return file;
        }


        private unsafe static byte[] CloneResult(ShadercCompilationResult result)
        {
            var length = result.GetLength();
            var bytecode = result.GetBytes();

            byte[] bytes = new byte[length];
            fixed (byte* ptr = bytes)
                Buffer.MemoryCopy(bytecode, ptr, length, length);
            return bytes;
        }

        internal static void Recompile(string name, string path)
        {
            if(Path.GetExtension(path) == ".glsl")
            {
                return;
            }
            _recompileQueue.Enqueue(path);
            
        }

        internal static void PlaybackRecompileCmds()
        {
            if (_recompileQueue.IsEmpty) return;

            HashSet<string> paths = new (_recompileQueue.Count);

            while(_recompileQueue.TryDequeue( out var path))
            {
                paths.Add(path);
            }

            foreach (var item in paths)
            {
                Compile(item);
            }
        }

        private class ShaderFile
        {
            public string FilePath;
            public string FileName;
            public byte[] PathBytes;
            public byte[] ShaderBytes;
            public bool Exists = false;
            public ShadercShaderKind ShaderStage;
            public ShadercSourceLanguage ShadingLanguage;
            public bool IsLibraryFile = false;
            public ConcurrentDictionary<string, byte> Users = [];
            

            public ShaderFile(string filePath)
            {
                if (File.Exists(filePath))
                {
                    ShaderStage = GetShaderKindFromFileExtention(filePath);
                    ShadingLanguage = GetShadingLanguage(filePath);
                    FilePath = filePath;
                    FileName = Path.GetFileName(filePath);
                    ShaderBytes = File.ReadAllBytes(filePath);
                    PathBytes = Encoding.UTF8.GetBytes(filePath);
                    Exists = true;
                    IsLibraryFile = IsShaderLibrary(filePath);
                }
                else
                {
                    Console.WriteLine("Shader file not found: {0}", filePath);
                }
            }

            public ShadercCompilationResult Compile(ThreadCompiler compiler)
            {
                compiler.SetShadingLanauge(ShadingLanguage);
                return compiler.Compiler.CompileIntoSpv(ShaderBytes, (uint)ShaderBytes.Length, ShaderStage, PathBytes, ENTRY_POINT_BYTES, compiler.Options);
            }
        }
    }
}
