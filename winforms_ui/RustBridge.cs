using System;
using System.Runtime.InteropServices;
using System.Text;

namespace AulaRgbApp
{
    public enum ConnectionMode
    {
        Disconnected = 0,
        Wired = 1,
        Wireless24G = 2,
        VirtualMock = 3,
        UnsupportedMock = 4
    }

    internal static class RustBridge
    {
        private const string DllName = "aula_rgb.dll";

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_init();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void aula_shutdown();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_connect();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_connect_virtual();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_get_frame_buffer(byte[] outRgb, int keyCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aula_get_last_packet_hex(byte[] buf, int bufLen);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern void aula_disconnect();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_get_connection_mode();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aula_get_last_error(byte[] buf, int bufLen);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aula_check_vendor_conflict(byte[] buf, int bufLen);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aula_get_device_name(byte[] buf, int bufLen);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aula_list_hid_devices(byte[] buf, int bufLen);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_set_solid_color(byte r, byte g, byte b);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_set_static_ex(
            byte colorMode, byte brightness,
            byte r1, byte g1, byte b1,
            byte r2, byte g2, byte b2);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_snow_clear_key(int ledIdx);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_trigger_reactive_key(int ledIdx);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_play_welcome_smiley();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_start_effect_ex(
            byte animId, byte colorMode, byte direction, byte speed, byte brightness,
            byte r1, byte g1, byte b1,
            byte r2, byte g2, byte b2);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_set_per_key_colors(byte[] rgbData, int keyCount);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_start_custom_scroll(byte[] rgbData, int keyCount, byte scrollMode, byte speed);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_start_per_key_layers(
            byte[] rgbData, byte[] fxData, int keyCount, byte scrollMode, byte speed);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_start_multi_layers(
            byte[] rgbData, int layerCount, int keyCount,
            byte[] fxData, byte[] motionData, byte[] speedData);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_start_animation(byte animId, byte speed, byte brightness, byte r, byte g, byte b);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_stop_animation();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern float aula_get_audio_level();

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_set_audio_focus(byte focus);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_start_audio_gradient(
            byte style, byte gradDir, byte colorMode, byte sensitivity, byte brightness,
            byte r1, byte g1, byte b1,
            byte r2, byte g2, byte b2);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        public static extern int aula_update_audio_params(
            byte style, byte gradDir, byte colorMode, byte sensitivity, byte brightness,
            byte r1, byte g1, byte b1,
            byte r2, byte g2, byte b2);

        [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
        private static extern int aula_poll_now_playing_thumbnail(
            byte[] titleBuf, int titleLen,
            byte[] imgBuf, int imgMaxLen,
            out int outImgLen);

        private static readonly byte[] SharedTitleBuf = new byte[512];
        private static readonly byte[] SharedImgBuf = new byte[1024 * 1024];

        public static bool PollNowPlaying(out string title, out byte[] thumbnailBytes)
        {
            int res = aula_poll_now_playing_thumbnail(SharedTitleBuf, SharedTitleBuf.Length, SharedImgBuf, SharedImgBuf.Length, out int imgLen);
            if (res == 1)
            {
                int nul = Array.IndexOf(SharedTitleBuf, (byte)0);
                int tlen = nul >= 0 ? nul : SharedTitleBuf.Length;
                title = Encoding.UTF8.GetString(SharedTitleBuf, 0, tlen);
                if (imgLen > 0)
                {
                    thumbnailBytes = new byte[imgLen];
                    Array.Copy(SharedImgBuf, thumbnailBytes, imgLen);
                }
                else
                {
                    thumbnailBytes = Array.Empty<byte>();
                }
                return true;
            }
            title = string.Empty;
            thumbnailBytes = Array.Empty<byte>();
            return false;
        }

        public static string GetLastError()
        {
            var buf = new byte[1024];
            int len = aula_get_last_error(buf, buf.Length);
            return len > 0 ? Encoding.UTF8.GetString(buf, 0, len) : string.Empty;
        }

        public static string CheckVendorConflict()
        {
            var buf = new byte[512];
            int has = aula_check_vendor_conflict(buf, buf.Length);
            if (has == 0) return null;
            int nul = Array.IndexOf(buf, (byte)0);
            int len = nul >= 0 ? nul : buf.Length;
            return len > 0 ? Encoding.UTF8.GetString(buf, 0, len) : "Vendor App";
        }

        public static string GetDeviceName()
        {
            var buf = new byte[512];
            int len = aula_get_device_name(buf, buf.Length);
            return len > 0 ? Encoding.UTF8.GetString(buf, 0, len) : "Chưa kết nối";
        }

        public static string ListHidDevices()
        {
            var buf = new byte[16384];
            int len = aula_list_hid_devices(buf, buf.Length);
            return len > 0 ? Encoding.UTF8.GetString(buf, 0, len) : string.Empty;
        }

        public static string GetLastPacketHex()
        {
            var buf = new byte[512];
            int len = aula_get_last_packet_hex(buf, buf.Length);
            return len > 0 ? Encoding.UTF8.GetString(buf, 0, len) : string.Empty;
        }
    }
}
