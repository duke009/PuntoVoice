using System.Runtime.InteropServices;

namespace PuntoVoice.Infrastructure.PostProcessing;

internal static class VulkanProbe
{
    private const int VkStructureTypeInstanceCreateInfo = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct VkInstanceCreateInfo
    {
        public int SType;
        public IntPtr PNext;
        public uint Flags;
        public IntPtr ApplicationInfo;
        public uint EnabledLayerCount;
        public IntPtr EnabledLayerNames;
        public uint EnabledExtensionCount;
        public IntPtr EnabledExtensionNames;
    }

    [DllImport("vulkan-1.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int vkCreateInstance(ref VkInstanceCreateInfo createInfo, IntPtr allocator, out IntPtr instance);

    [DllImport("vulkan-1.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern void vkDestroyInstance(IntPtr instance, IntPtr allocator);

    [DllImport("vulkan-1.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int vkEnumeratePhysicalDevices(IntPtr instance, ref uint count, IntPtr devices);

    public static bool HasVulkanDevice()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        if (!NativeLibrary.TryLoad("vulkan-1.dll", out IntPtr vulkanLibrary))
        {
            return false;
        }

        NativeLibrary.Free(vulkanLibrary);
        IntPtr instance = IntPtr.Zero;
        try
        {
            var createInfo = new VkInstanceCreateInfo
            {
                SType = VkStructureTypeInstanceCreateInfo
            };

            if (vkCreateInstance(ref createInfo, IntPtr.Zero, out instance) != 0 || instance == IntPtr.Zero)
            {
                return false;
            }

            uint count = 0;
            if (vkEnumeratePhysicalDevices(instance, ref count, IntPtr.Zero) != 0)
            {
                return false;
            }

            return count > 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (instance != IntPtr.Zero)
            {
                try
                {
                    vkDestroyInstance(instance, IntPtr.Zero);
                }
                catch
                {
                }
            }
        }
    }
}
