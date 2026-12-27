using Brutal;

namespace RailWerkz.Vulkan;

/// What a graphics pipeline draws with. Either Formats (dynamic rendering into a RenderTarget) or RenderPass (the
/// present pass) says where it draws.
public sealed class PipelineDesc
{
    public required Shader Vertex { get; init; }
    /// None for a depth-only pass.
    public Shader? Fragment { get; init; }
    public required VkPipelineLayout Layout { get; init; }

    /// Vertex layout and stride; none for pipelines that make their vertices in the shader (fullscreen passes).
    public VertexAttribute[] Attributes { get; init; } = [];
    public int Stride { get; init; }

    /// Per-instance attributes and their stride (binding 1), if it draws instances.
    public VertexAttribute[] InstanceAttributes { get; init; } = [];
    public int InstanceStride { get; init; }

    public VkCullModeFlags Cull { get; init; } = VkCullModeFlags.BackBit;

    /// Reverse-Z: GreaterOrEqual. Off for fullscreen passes.
    public bool DepthTest { get; init; } = true;
    public bool DepthWrite { get; init; } = true;

    /// Drawn only where it's nearer than what's there, not where it's level with it (Greater): what's drawn before it is kept on a tie.
    public bool DepthNearer { get; init; }

    /// Draws depth alone, one sample per pixel (a shadow map).
    public bool DepthOnly { get; init; }

    /// One sample per pixel whatever the world's target takes (drawing into a target of its own, such as an impostor's atlas).
    public bool SingleSample { get; init; }
    public float DepthBiasConstant { get; init; }
    public float DepthBiasSlope { get; init; }

    /// Colour added over what's there, which is kept by the alpha (premultiplied, the way volumes composite).
    public bool Blend { get; init; }

    /// Colour laid over what's there by its alpha (straight, as ImGui draws).
    public bool Over { get; init; }

    /// Writes none of the colour (depth alone, into the world's target as it's drawn: a depth pass before the colour's).
    public bool NoColor { get; init; }

    /// Only the triangles' edges drawn (where the device can: Gpu.Wireframe).
    public bool Wireframe { get; init; }

    public VkFormat ColorFormat { get; init; } = VkFormat.R16G16B16A16SFloat;
    public VkFormat DepthFormat { get; init; } = RenderTarget.DepthFormat;
    public VkRenderPass RenderPass { get; init; }
}

/// Graphics pipelines and their layouts. Viewport and scissor are always dynamic.
public static unsafe class Pipelines
{
    /// A layout with push constants only (visible to both stages) and any descriptor set layouts.
    public static VkPipelineLayout Layout(int pushBytes, params VkDescriptorSetLayout[] sets) =>
        Layout(VkShaderStageFlags.VertexBit | VkShaderStageFlags.FragmentBit, pushBytes, sets);

    /// A compute pipeline's layout: its push constants given to the compute stage (a layout's push constants reach only the stages it
    /// names).
    public static VkPipelineLayout ComputeLayout(int pushBytes, params VkDescriptorSetLayout[] sets) =>
        Layout(VkShaderStageFlags.ComputeBit, pushBytes, sets);

    private static VkPipelineLayout Layout(VkShaderStageFlags stages, int pushBytes, VkDescriptorSetLayout[] sets)
    {
        var range = new VkPushConstantRange
        {
            StageFlags = stages,
            Offset = (ByteSize32)0,
            Size = (ByteSize32)pushBytes,
        };
        return Gpu.Device.CreatePipelineLayout(sets, pushBytes > 0 ? [range] : [], Gpu.Device.VkAllocator);
    }

    public static VkPipeline Create(PipelineDesc desc)
    {
        fixed (byte* main = "main\0"u8)
        {
            var stages = stackalloc VkPipelineShaderStageCreateInfo[2];
            stages[0] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.VertexBit, Module = desc.Vertex.Module, Name = main };
            if (desc.Fragment is not null)
                stages[1] = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.FragmentBit, Module = desc.Fragment.Module, Name = main };

            var emptyInput = new VkPipelineVertexInputStateCreateInfo();
            var vertexInput = Mesh.Input(desc.Attributes, Math.Max(desc.Stride, 4), desc.InstanceAttributes, desc.InstanceStride);
            VkPipelineVertexInputStateCreateInfo* input = vertexInput;
            if (desc.Attributes.Length == 0)
                input = &emptyInput;
            var inputAssembly = new VkPipelineInputAssemblyStateCreateInfo { Topology = VkPrimitiveTopology.TriangleList };
            var viewport = new VkPipelineViewportStateCreateInfo { ViewportCount = 1, ScissorCount = 1 };
            var raster = new VkPipelineRasterizationStateCreateInfo
            {
                PolygonMode = desc.Wireframe && Gpu.Wireframe ? VkPolygonMode.Line : VkPolygonMode.Fill,
                CullMode = desc.Cull,
                FrontFace = VkFrontFace.CounterClockwise,
                LineWidth = 1f,
                DepthBiasEnable = new Bool32(desc.DepthBiasConstant != 0f || desc.DepthBiasSlope != 0f),
                DepthBiasConstantFactor = desc.DepthBiasConstant,
                DepthBiasSlopeFactor = desc.DepthBiasSlope,
            };
            var samples = desc.RenderPass.IsNull() && !desc.DepthOnly && !desc.SingleSample ? RenderTarget.Samples : VkSampleCountFlags._1Bit;
            var multisample = new VkPipelineMultisampleStateCreateInfo
            {
                RasterizationSamples = samples,
                AlphaToCoverageEnable = new Bool32(false),
            };
            var depth = new VkPipelineDepthStencilStateCreateInfo
            {
                DepthTestEnable = new Bool32(desc.DepthTest),
                DepthWriteEnable = new Bool32(desc.DepthWrite),
                DepthCompareOp = desc.DepthNearer ? VkCompareOp.Greater : VkCompareOp.GreaterOrEqual,
            };
            var attachment = new VkPipelineColorBlendAttachmentState
            {
                ColorWriteMask = desc.NoColor ? 0
                    : VkColorComponentFlags.RBit | VkColorComponentFlags.GBit | VkColorComponentFlags.BBit | VkColorComponentFlags.ABit,
                BlendEnable = new Bool32(desc.Blend || desc.Over),
                SrcColorBlendFactor = desc.Over ? VkBlendFactor.SrcAlpha : VkBlendFactor.One,
                DstColorBlendFactor = desc.Over ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.SrcAlpha,
                ColorBlendOp = VkBlendOp.Add,
                SrcAlphaBlendFactor = desc.Over ? VkBlendFactor.One : VkBlendFactor.Zero,
                DstAlphaBlendFactor = desc.Over ? VkBlendFactor.OneMinusSrcAlpha : VkBlendFactor.One,
                AlphaBlendOp = VkBlendOp.Add,
            };
            var blend = new VkPipelineColorBlendStateCreateInfo { AttachmentCount = desc.DepthOnly ? 0 : 1, Attachments = desc.DepthOnly ? null : &attachment };
            var dynamicStates = stackalloc VkDynamicState[] { VkDynamicState.Viewport, VkDynamicState.Scissor };
            var dynamic = new VkPipelineDynamicStateCreateInfo { DynamicStateCount = 2, DynamicStates = dynamicStates };

            var colorFormat = desc.ColorFormat;
            var rendering = new VkPipelineRenderingCreateInfo
            {
                ColorAttachmentCount = desc.DepthOnly ? 0 : 1,
                ColorAttachmentFormats = desc.DepthOnly ? null : &colorFormat,
                DepthAttachmentFormat = desc.DepthFormat,
            };

            var info = new VkGraphicsPipelineCreateInfo
            {
                Next = desc.RenderPass.IsNull() ? &rendering : null,
                StageCount = desc.Fragment is null ? 1 : 2,
                Stages = stages,
                VertexInputState = input,
                InputAssemblyState = &inputAssembly,
                ViewportState = &viewport,
                RasterizationState = &raster,
                MultisampleState = &multisample,
                DepthStencilState = &depth,
                ColorBlendState = &blend,
                DynamicState = &dynamic,
                Layout = desc.Layout,
                RenderPass = desc.RenderPass,
            };
            var pipeline = Gpu.Device.CreateGraphicsPipeline(default, info, Gpu.Device.VkAllocator);
            GC.KeepAlive(vertexInput);
            return pipeline;
        }
    }

    /// A compute pipeline.
    public static VkPipeline CreateCompute(Shader shader, VkPipelineLayout layout)
    {
        fixed (byte* main = "main\0"u8)
        {
            var info = new VkComputePipelineCreateInfo
            {
                Stage = new VkPipelineShaderStageCreateInfo { Stage = VkShaderStageFlags.ComputeBit, Module = shader.Module, Name = main },
                Layout = layout,
            };
            return Gpu.Device.CreateComputePipeline(default, info, Gpu.Device.VkAllocator);
        }
    }

    /// Viewport and scissor over the whole target. The viewport is flipped (negative height) so +Y is up in clip space,
    /// as in every other API; depth runs 0..1.
    public static void SetViewport(CommandBuffer cmd, int2 size)
    {
        cmd.SetViewport(0, [new VkViewport { X = 0f, Y = size.Y, Width = size.X, Height = -size.Y, MinDepth = 0f, MaxDepth = 1f }]);
        cmd.SetScissor(0, [new VkRect2D(size.X, size.Y)]);
    }

    public static void Destroy(VkPipeline pipeline, VkPipelineLayout layout)
    {
        Gpu.Defer(() =>
        {
            Gpu.Device.DestroyPipeline(pipeline, Gpu.Device.VkAllocator);
            if (!layout.IsNull())
                Gpu.Device.DestroyPipelineLayout(layout, Gpu.Device.VkAllocator);
        });
    }
}
