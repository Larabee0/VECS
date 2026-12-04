using BepuUtilities.Collections;
using System;
using System.Collections.Generic;
using VECS.Threading;
using Vortice.Vulkan;

namespace VECS
{
    public enum PassType
    {
        Render,
        Compute
    }

    [Flags]
    public enum PassCategory
    {
        None = 0,
        GlobalMap = 1,
        PreRendering = 2,
        PreOpaque = 4,
        Opaque = 8,
        Transparent = 16,
        PostRendering = 32,
        PostProcessing = 64,
        UI = 128,
        All = GlobalMap | PreRendering | PreOpaque | Opaque | Transparent | PostRendering | PostProcessing | UI,

        MainView = PreRendering | PreOpaque | Opaque | Transparent | PostRendering | PostProcessing | UI,
        SecondaryView = PreRendering | PreOpaque | Opaque | Transparent | PostRendering,
    }

    public static class PassCategoryExtensions
    {
        public static int GetGroupCount(this PassCategory category)
        {
            switch (category)
            {
                case PassCategory.All:
                    return 7;
                case PassCategory.MainView:
                    return 6;
                case PassCategory.SecondaryView:
                    return 4;
            }
            int j = 0;
            for (PassCategory i = PassCategory.GlobalMap; i <= PassCategory.UI; i = (PassCategory)((int)i * 2))
            {
                if ((category & i) == 0) continue;
                j++;
            }
            return j;
        }

    }
    public delegate void RenderPassAction(RendererFrameInfo frameInfo, ref QuickDictionary<int, VkImageLayout, IntEqualityComparer> barrierTracker);
    public class RenderPass
    {
        public readonly string Name;
        public readonly PassType PassType;
        public readonly PassCategory PassCategory;

        public readonly List<RenderPassAttachmentUsageInfo> Attachments = [];

        public readonly List<string> DependantPasses = [];

        public RenderPassAction ExecuteFunc;

        public Func<RendererFrameInfo, bool> HasCommands;

        internal int ImageMemoryBarrierStackSize;

        public RenderPass(string name, PassType passType, PassCategory passCategory, List<RenderPassAttachmentUsageInfo> attachments, List<string> dependantPasses, RenderPassAction executeFunc, Func<RendererFrameInfo, bool> hasCommands)
        {
            Name = name;
            PassType = passType;
            PassCategory = passCategory;
            Attachments = attachments;
            DependantPasses = dependantPasses;
            ExecuteFunc = executeFunc;
            HasCommands = hasCommands;
            ValidatePassCategory();
        }

        public RenderPass(string name, PassType passType, PassCategory passCategory, List<RenderPassAttachmentUsageInfo> attachments, RenderPassAction executeFunc, Func<RendererFrameInfo, bool> hasCommands)
        {
            Name = name;
            PassType = passType;
            PassCategory = passCategory;
            Attachments = attachments;
            ExecuteFunc = executeFunc;
            HasCommands = hasCommands;
            ValidatePassCategory();
        }

        public RenderPass(string name, PassType passType, PassCategory passCategory, List<RenderPassAttachmentUsageInfo> attachments, List<string> dependantPasses, RenderPassAction executeFunc)
        {
            Name = name;
            PassType = passType;
            PassCategory = passCategory;
            Attachments = attachments;
            DependantPasses = dependantPasses;
            ExecuteFunc = executeFunc;
            HasCommands = RenderGraph.AlwaysRun;
            ValidatePassCategory();
        }

        public RenderPass(string name, PassType passType, PassCategory passCategory, List<RenderPassAttachmentUsageInfo> attachments, RenderPassAction executeFunc)
        {
            Name = name;
            PassType = passType;
            PassCategory = passCategory;
            Attachments = attachments;
            ExecuteFunc = executeFunc;
            HasCommands = RenderGraph.AlwaysRun;
            ValidatePassCategory();
        }

        public override string ToString()
        {
            return Name;
        }

        private void ValidatePassCategory()
        {
            for (PassCategory i = PassCategory.GlobalMap; i <= PassCategory.UI; i = (PassCategory)((int)i * 2))
            {
                if(PassCategory == i)
                {
                    return;
                }
            }

            if(PassCategory == PassCategory.None)
            {
                throw new ArgumentException("PassCategory cannot be None");
            }
            throw new ArgumentException($"PassCategory '{PassCategory}' is a Combination category. Passes can only be defined into the discrete categories, the masks are exclusively for rendergraph execution.");
        }
    }

    public readonly struct RenderPassAttachmentUsageInfo
    {
        public readonly string AttachmentResourceName;
        public readonly VkImageLayout InputLayoutExpectations;
        public readonly VkImageLayout OutputLayout;
        public readonly bool InternalOnly;


        public RenderPassAttachmentUsageInfo(string attachmentResourceName)
        {
            AttachmentResourceName = attachmentResourceName;
            InputLayoutExpectations = VkImageLayout.Undefined;
            OutputLayout = VkImageLayout.Undefined;
            InternalOnly = false;
        }

        public RenderPassAttachmentUsageInfo(string attachmentResourceName, VkImageLayout inputLayoutExpectations, VkImageLayout outputLayout)
        {
            AttachmentResourceName = attachmentResourceName;
            InputLayoutExpectations = inputLayoutExpectations;
            OutputLayout = outputLayout;
            InternalOnly = false;
        }

        public RenderPassAttachmentUsageInfo(string attachmentResourceName, VkImageLayout inputLayoutExpectations, VkImageLayout outputLayout, bool internalOnly)
        {
            AttachmentResourceName = attachmentResourceName;
            InputLayoutExpectations = inputLayoutExpectations;
            OutputLayout = outputLayout;
            InternalOnly = internalOnly;
        }

        public override string ToString()
        {
            return AttachmentResourceName;
        }
    }
}
