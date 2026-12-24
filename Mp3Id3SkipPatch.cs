using System;
using System.IO;
using System.Threading;
using Crosstales.Common.Util;
using Crosstales.Radio;
using Crosstales.Radio.Model;
using Crosstales.Radio.Util;
using HarmonyLib;
using UnityEngine;

namespace PCBSJS;

[HarmonyPatch(typeof(RadioPlayer), "readStreamLegacy")]
internal static class Mp3Id3SkipPatch
{
    private const string FilePrefix = "file://";

    private static bool Prefix(
        RadioPlayer __instance,
        ref RadioStation _station,
        ref bool _playback,
        ref Stream _ms,
        ref bool _error,
        ref string _errorMessage,
        ref bool ___readThreadRunning)
    {
        if (_station == null ||
            string.IsNullOrEmpty(_station.Url) ||
            !_station.Url.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        int cacheBytes = __instance.CacheStreamSize * 1024;
        ___readThreadRunning = true;

        try
        {
            string localPath = ResolveLocalPath(_station.Url);
            using FileStream stream = File.OpenRead(localPath);

            SkipId3v2Tags(stream);

            byte[] buffer = new byte[_station.ChunkSize * 1024];
            _playback = true;
            Context.TotalDataRequests++;
            _station.TotalDataRequests++;

            while (_playback)
            {
                int bytesRead = stream.Read(buffer, 0, buffer.Length);
                if (bytesRead <= 0)
                {
                    Thread.Sleep(10);
                    continue;
                }

                Context.TotalDataSize += bytesRead;
                _station.TotalDataSize += bytesRead;

                while (_ms.Length - _ms.Position >= cacheBytes / 2 && _playback)
                {
                    Thread.Sleep(1);
                }

                if (_playback)
                {
                    _ms.Write(buffer, 0, bytesRead);
                }
            }
        }
        catch (Exception ex)
        {
            _error = true;
            _errorMessage = _station.Name + Environment.NewLine +
                            "Could not read url after " + BaseHelper.FormatSecondsToHourMinSec(__instance.PlayTime) + "!" +
                            Environment.NewLine + ex;
            Debug.LogError(_errorMessage);
            _playback = false;
        }
        finally
        {
            ___readThreadRunning = false;
        }

        return false;
    }

    private static string ResolveLocalPath(string url)
    {
        string rawPath = url.Substring(FilePrefix.Length);
        if (File.Exists(rawPath))
        {
            return rawPath;
        }

        return new Uri(url).LocalPath;
    }

    private static long SkipId3v2Tags(Stream stream)
    {
        long offset = 0;
        byte[] header = new byte[10];

        while (true)
        {
            stream.Position = offset;
            if (ReadExact(stream, header, 0, 10) < 10)
            {
                break;
            }

            if (header[0] != (byte)'I' || header[1] != (byte)'D' || header[2] != (byte)'3' ||
                header[3] == 0xFF || header[4] == 0xFF ||
                (header[6] & 0x80) != 0 || (header[7] & 0x80) != 0 ||
                (header[8] & 0x80) != 0 || (header[9] & 0x80) != 0)
            {
                break;
            }

            int tagSize = ((header[6] & 0x7F) << 21)
                        | ((header[7] & 0x7F) << 14)
                        | ((header[8] & 0x7F) << 7)
                        | (header[9] & 0x7F);
            bool hasFooter = (header[5] & 0x10) != 0;
            long nextOffset = offset + 10L + tagSize + (hasFooter ? 10L : 0L);

            if (nextOffset <= offset || nextOffset >= stream.Length)
            {
                break;
            }

            offset = nextOffset;
        }

        stream.Position = offset;
        return offset;
    }

    private static int ReadExact(Stream stream, byte[] buffer, int offset, int count)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = stream.Read(buffer, offset + totalRead, count - totalRead);
            if (read <= 0)
            {
                break;
            }

            totalRead += read;
        }

        return totalRead;
    }
}
