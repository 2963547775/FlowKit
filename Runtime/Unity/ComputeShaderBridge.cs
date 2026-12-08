using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace FlowKit.Unity
{
    /// <summary>
    /// 一个 compute kernel 的 GPU 管道封装。
    ///
    /// 负责：结构化缓冲区的注册 / 按需扩容 / 释放 / 绑定、标量与向量参数设置、
    /// 按元素数派发（线程组大小从 kernel 自己读）、同步读回。
    ///
    /// 不负责：异步读回、多 kernel 共享缓冲区、indirect dispatch。
    /// 它不碰槽、不含业务逻辑，生命周期跟宿主步骤一致：Setup 里 new，Teardown 里 Dispose。
    /// </summary>
    public sealed class ComputeShaderBridge : IDisposable
    {
        private sealed class BufferEntry
        {
            public int Stride;
            public int Capacity;
            public GraphicsBuffer Buffer;
        }

        private readonly string _label;
        private readonly Dictionary<string, BufferEntry> _buffers = new Dictionary<string, BufferEntry>();
        private readonly List<string> _registered = new List<string>();

        private ComputeShader _shader;
        private string _kernelName;
        private int _kernel = -1;
        private int _groupSizeX = 1;
        private bool _disposed;

        /// <summary>
        /// </summary>
        /// <param name="label">错误信息的前缀，通常传步骤名。可以为空。</param>
        public ComputeShaderBridge(string label = null)
        {
            _label = label;
        }

        /// <summary>已注册的缓冲区数量。</summary>
        public int BufferCount => _registered.Count;

        /// <summary>当前绑定的 kernel 是否可用。</summary>
        public bool IsBound => !_disposed && _shader != null && _kernel >= 0;

        // ===================== 缓冲区 =====================

        /// <summary>
        /// 注册一个结构化缓冲区。name 必须与 shader 里的属性名逐字一致。
        /// </summary>
        /// <param name="name">shader 属性名，例如 "_Vertices"。</param>
        /// <param name="strideBytes">单个元素的字节数：Vector3 传 12，float 传 4。</param>
        /// <param name="initialCapacity">初始元素个数，必须大于 0。</param>
        public void RegisterBuffer(string name, int strideBytes, int initialCapacity)
        {
            ThrowIfDisposed();
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("缓冲区名不能为空。", nameof(name));
            if (strideBytes <= 0)
                throw new ArgumentOutOfRangeException(nameof(strideBytes), "元素字节数必须大于 0。");
            if (initialCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(initialCapacity), "初始容量必须大于 0。");
            if (_buffers.ContainsKey(name))
                throw new FlowException($"{Prefix}缓冲区「{name}」已经注册过。");

            var entry = new BufferEntry
            {
                Stride = strideBytes,
                Capacity = initialCapacity,
                Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, initialCapacity, strideBytes),
            };

            _buffers.Add(name, entry);
            _registered.Add(name);
        }

        /// <summary>
        /// 泛型便利版：stride 用 <see cref="Marshal.SizeOf{T}"/> 推出。
        /// T 必须是 blittable struct（Vector3、float 这类），否则会抛异常。
        /// </summary>
        public void RegisterBuffer<T>(string name, int initialCapacity) where T : struct
        {
            RegisterBuffer(name, Marshal.SizeOf<T>(), initialCapacity);
        }

        /// <summary>
        /// 容量不够时重建缓冲区。够用就直接返回，不重建。
        /// 已经绑定 kernel 时，新缓冲区会自动重新绑上去，调用方不用管。
        /// </summary>
        public void EnsureCapacity(string name, int capacity)
        {
            ThrowIfDisposed();
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(capacity), "容量必须大于 0。");

            var entry = Require(name);
            bool needNew = entry.Buffer == null || capacity > entry.Capacity;
            if (!needNew)
                return;

            if (entry.Buffer != null)
            {
                entry.Buffer.Release();
                entry.Buffer = null;
            }

            entry.Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, entry.Stride);
            entry.Capacity = capacity;

            if (_shader != null && _kernel >= 0)
                _shader.SetBuffer(_kernel, name, entry.Buffer);
        }

        /// <summary>
        /// 立刻释放所有缓冲区的显存，保留注册表与容量记录。下次 EnsureCapacity 会按需重建。
        ///
        /// 用途：同步读回拿到数据后，这一轮不再需要 GPU 侧的数据，就把它放掉，
        /// 而不是一直挂到 Teardown。代价是下一轮多一次分配。
        /// </summary>
        public void ReleaseBuffers()
        {
            ThrowIfDisposed();

            for (int i = 0; i < _registered.Count; i++)
            {
                var entry = _buffers[_registered[i]];
                if (entry.Buffer == null) continue;
                entry.Buffer.Release();
                entry.Buffer = null;
            }
        }

        /// <summary>
        /// 把所有已注册的缓冲区扩到至少 capacity。
        /// 一次派发通常同时写多个缓冲区（输入 → 输出），先调这个，
        /// 避免只给其中一个扩容、另一个在派发或读回时溢出。
        /// </summary>
        public void EnsureCapacityAll(int capacity)
        {
            ThrowIfDisposed();
            if (capacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(capacity), "容量必须大于 0。");

            for (int i = 0; i < _registered.Count; i++)
                EnsureCapacity(_registered[i], capacity);
        }

        // ===================== 绑定与参数 =====================

        /// <summary>
        /// 绑定 shader 与 kernel，并把所有已注册的缓冲区 SetBuffer 到该 kernel。
        /// 每轮调用是幂等的：shader 与 kernel 名都没变时只重绑缓冲区。
        ///
        /// shader 为空、平台不支持 compute、kernel 找不到，都在这里抛 FlowException——
        /// 这样「配置漏了」会经由 Pipeline 的 RunError 显示在 Inspector 红框里，而不是静默跳过。
        /// </summary>
        public void Bind(ComputeShader shader, string kernelName)
        {
            ThrowIfDisposed();
            if (shader == null)
                throw new FlowException($"{Prefix}没有指定 Compute Shader。");
            if (!SystemInfo.supportsComputeShaders)
                throw new FlowException($"{Prefix}当前平台不支持 Compute Shader。");
            if (string.IsNullOrEmpty(kernelName))
                throw new FlowException($"{Prefix}kernel 名为空。");

            if (_shader == shader && _kernelName == kernelName && _kernel >= 0)
            {
                RebindBuffers();
                return;
            }

            int kernel;
            try
            {
                kernel = shader.FindKernel(kernelName);
            }
            catch (Exception e)
            {
                throw new FlowException(
                    $"{Prefix}找不到 kernel「{kernelName}」，检查 shader 里的 #pragma kernel {kernelName}。", e);
            }

            shader.GetKernelThreadGroupSizes(kernel, out uint sizeX, out _, out _);
            if (sizeX == 0)
                throw new FlowException($"{Prefix}kernel「{kernelName}」的线程组大小是 0。");

            _shader = shader;
            _kernelName = kernelName;
            _kernel = kernel;
            _groupSizeX = (int)sizeX;

            RebindBuffers();
        }

        /// <summary>上传数组前 count 个元素。count 超过当前容量时自动扩容。</summary>
        public void SetData<T>(string name, T[] data, int count) where T : struct
        {
            ThrowIfDisposed();
            if (data == null)
                throw new ArgumentNullException(nameof(data));

            var entry = Require(name);
            if (count < 0 || count > data.Length)
                throw new ArgumentOutOfRangeException(nameof(count), $"count 必须在 0..{data.Length} 之间。");
            if (count == 0)
                return;

            int stride = Marshal.SizeOf<T>();
            if (stride != entry.Stride)
                throw new FlowException(
                    $"{Prefix}缓冲区「{name}」的元素字节数是 {entry.Stride}，但传入的是 {stride}。检查泛型参数。");

            if (count > entry.Capacity)
                EnsureCapacity(name, count);

            entry.Buffer.SetData(data, 0, 0, count);
        }

        public void SetInt(string name, int value)
        {
            ThrowIfDisposed();
            RequireShader().SetInt(name, value);
        }

        public void SetFloat(string name, float value)
        {
            ThrowIfDisposed();
            RequireShader().SetFloat(name, value);
        }

        public void SetVector(string name, Vector4 value)
        {
            ThrowIfDisposed();
            RequireShader().SetVector(name, value);
        }

        // ===================== 派发与读回 =====================

        /// <summary>
        /// 按元素数派发。组数 = ceil(elementCount / 该 kernel 的线程组大小 X)。
        /// 线程组大小从 shader 的 [numthreads] 读，调用方不用传、也不会算错。
        /// </summary>
        public void Dispatch(int elementCount)
        {
            ThrowIfDisposed();
            var shader = RequireShader();
            if (elementCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(elementCount), "元素数必须大于 0。");

            int groups = (elementCount + _groupSizeX - 1) / _groupSizeX;
            shader.Dispatch(_kernel, groups, 1, 1);
        }

        /// <summary>同步读回前 count 个元素，返回新数组。</summary>
        public T[] Read<T>(string name, int count) where T : struct
        {
            var result = new T[count];
            Read(name, result, count);
            return result;
        }

        /// <summary>
        /// 同步读回前 count 个元素，写进调用方给的数组。
        ///
        /// 这是"缓冲复用"的入口：缓冲区留在 GPU 上不动，CPU 侧的目标数组也不重新分配。
        /// 按块反复调用的场景（池里淘汰下来的句柄被改造成另一块）靠它避免每轮 new 一个大数组——
        /// 502² 的 float 是 1 MB，直接进大对象堆，攒几下就是一次 Gen2 GC。
        /// </summary>
        public void Read<T>(string name, T[] destination, int count) where T : struct
        {
            ThrowIfDisposed();
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            var entry = Require(name);
            if (count < 0 || count > entry.Capacity)
                throw new ArgumentOutOfRangeException(
                    nameof(count),
                    $"要读 {count} 个元素，但缓冲区「{name}」只有 {entry.Capacity} 个。" +
                    $"派发前先用 EnsureCapacityAll({count}) 把所有缓冲区备足。");

            if (destination.Length < count)
                throw new ArgumentException(
                    $"目标数组只有 {destination.Length} 个元素，装不下 {count} 个。", nameof(destination));

            int stride = Marshal.SizeOf<T>();
            if (stride != entry.Stride)
                throw new FlowException(
                    $"{Prefix}缓冲区「{name}」的元素字节数是 {entry.Stride}，但读回的是 {stride}。检查泛型参数。");

            if (count > 0)
                entry.Buffer.GetData(destination, 0, 0, count);
        }

        // ===================== 释放 =====================

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            for (int i = 0; i < _registered.Count; i++)
            {
                var entry = _buffers[_registered[i]];
                if (entry.Buffer != null)
                {
                    entry.Buffer.Release();
                    entry.Buffer = null;
                }
            }

            _buffers.Clear();
            _registered.Clear();
            _shader = null;
            _kernelName = null;
            _kernel = -1;
        }

        // ===================== 内部 =====================

        private string Prefix => string.IsNullOrEmpty(_label) ? string.Empty : _label + "：";

        private BufferEntry Require(string name)
        {
            if (string.IsNullOrEmpty(name))
                throw new ArgumentException("缓冲区名不能为空。", nameof(name));
            if (!_buffers.TryGetValue(name, out var entry))
                throw new FlowException($"{Prefix}缓冲区「{name}」没有注册过，先调用 RegisterBuffer。");
            return entry;
        }

        private ComputeShader RequireShader()
        {
            if (_shader == null || _kernel < 0)
                throw new FlowException($"{Prefix}还没有绑定 kernel，先调用 Bind。");
            return _shader;
        }

        private void RebindBuffers()
        {
            if (_shader == null || _kernel < 0)
                return;

            for (int i = 0; i < _registered.Count; i++)
            {
                string name = _registered[i];
                var buffer = _buffers[name].Buffer;
                if (buffer == null) continue;   // ReleaseBuffers 之后还没重建，跳过
                _shader.SetBuffer(_kernel, name, buffer);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ComputeShaderBridge));
        }
    }
}
