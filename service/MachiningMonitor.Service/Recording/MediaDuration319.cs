// Shared MA behavior: Recording_Duration.ps1
#nullable disable
using System;
using System.IO;
using System.Text;

namespace MachiningMonitor
{

    /// <summary>
    /// Reads WAV and MP4 timing information from media headers without launching a decoder.
    /// </summary>
    public static class MediaDuration161
    {

        /// <summary>
        /// Represents an MP4 atom extent while locating duration metadata within the file.
        /// </summary>
        struct Box
        {
            public string Type;
            public long Data, End;
        }

        /// <summary>Reads an unsigned 32-bit big-endian MP4 field and rejects truncated input.</summary>
        static uint U32(BinaryReader r)
        {
            byte[] b = r.ReadBytes(4);
            if (b.Length != 4)
                throw new EndOfStreamException();
            return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
        }

        /// <summary>Combines two big-endian words into an unsigned 64-bit MP4 field.</summary>
        static ulong U64(BinaryReader r)
        {
            return ((ulong)U32(r) << 32) | U32(r);
        }

        /// <summary>Reads an exact-length ASCII container identifier and rejects a truncated header.</summary>
        static string Text(BinaryReader r, int n)
        {
            byte[] b = r.ReadBytes(n);
            if (b.Length != n)
                throw new EndOfStreamException();
            return Encoding.ASCII.GetString(b);
        }

        /// <summary>Reads the next bounded MP4 box, supporting extended sizes and boxes extending to their parent boundary.</summary>
        static bool Next(BinaryReader r, long limit, out Box box)
        {
            // Reject malformed sizes before seeking so damaged media cannot make the parser loop or escape the parent box.
            box = new Box();
            long start = r.BaseStream.Position;
            if (limit - start < 8)
                return false;
            ulong size = U32(r);
            string type = Text(r, 4);
            if (size == 1)
                size = U64(r);
            if (size == 0)
                size = (ulong)(limit - start);
            if (size > (ulong)(limit - start) || size < (ulong)(r.BaseStream.Position - start))
                return false;
            box.Type = type;
            box.Data = r.BaseStream.Position;
            box.End = start + (long)size;
            return box.End > start;
        }

        /// <summary>Reads an MP4 media box and returns duration only for the requested audio or video handler.</summary>
        static double Media(BinaryReader r, long end, bool video)
        {
            // Handle both duration field widths and divide by the track's own timescale rather than the movie-wide duration.
            string handler = null;
            double seconds = -1;
            Box box;
            while (Next(r, end, out box))
            {
                if (box.Type == "hdlr" && box.End - box.Data >= 12)
                {
                    r.BaseStream.Position = box.Data + 8;
                    handler = Text(r, 4);
                }

                if (box.Type == "mdhd" && box.End - box.Data >= 24)
                {
                    r.BaseStream.Position = box.Data;
                    byte version = r.ReadByte();
                    if (version == 0 || (version == 1 && box.End - box.Data >= 36))
                    {
                        r.BaseStream.Position = box.Data + (version == 1 ? 20 : 12);
                        uint scale = U32(r);
                        ulong duration = version == 1 ? U64(r) : U32(r);
                        if (scale > 0 && duration != (version == 1 ? ulong.MaxValue : uint.MaxValue))
                            seconds = (double)duration / scale;
                    }
                }

                r.BaseStream.Position = box.End;
            }

            return handler == (video ? "vide" : "soun") ? seconds : -1;
        }

        /// <summary>Finds the media duration of a matching MP4 track without using unrelated track metadata.</summary>
        static double Track(BinaryReader r, long end, bool video)
        {
            Box box;
            while (Next(r, end, out box))
            {
                if (box.Type == "mdia")
                {
                    double seconds = Media(r, box.End, video);
                    if (seconds >= 0)
                        return seconds;
                }

                r.BaseStream.Position = box.End;
            }

            return -1;
        }

        /// <summary>Searches the movie&apos;s tracks for the requested audio or video duration.</summary>
        static double Movie(BinaryReader r, long end, bool video)
        {
            Box box;
            while (Next(r, end, out box))
            {
                if (box.Type == "trak")
                {
                    double seconds = Track(r, box.End, video);
                    if (seconds >= 0)
                        return seconds;
                }

                r.BaseStream.Position = box.End;
            }

            return -1;
        }

        /// <summary>Reads RIFF or RF64 audio data size and byte rate to calculate recorded WAV duration.</summary>
        static double Wav(BinaryReader r)
        {
            // Respect chunk padding and RF64 extended sizes; incomplete files are limited to the bytes actually present.
            string riff = Text(r, 4);
            if (riff != "RIFF" && riff != "RF64")
                return -1;
            r.ReadUInt32();
            if (Text(r, 4) != "WAVE")
                return -1;
            uint rate = 0;
            ulong data = 0, rf64 = 0;
            bool found = false;
            while (r.BaseStream.Length - r.BaseStream.Position >= 8)
            {
                string kind = Text(r, 4);
                uint size = r.ReadUInt32();
                long start = r.BaseStream.Position;
                if (kind == "fmt " && size >= 12)
                {
                    r.BaseStream.Position = start + 8;
                    rate = r.ReadUInt32();
                }

                if (kind == "ds64" && size >= 16)
                {
                    r.BaseStream.Position = start + 8;
                    rf64 = r.ReadUInt64();
                }

                if (kind == "data")
                {
                    data = (size == uint.MaxValue && rf64 > 0) ? rf64 : size;
                    data = Math.Min(data, (ulong)(r.BaseStream.Length - start));
                    found = true;
                    if (rate > 0)
                        return (double)data / rate;
                }

                long next = start + size + (size % 2);
                if (next <= start || next > r.BaseStream.Length)
                    break;
                r.BaseStream.Position = next;
            }

            return found && rate > 0 ? (double)data / rate : -1;
        }

        /// <summary>Reads recorded media duration directly from WAV or MP4 metadata without starting another process.</summary>
        public static double Read(string path, bool video)
        {
            // Return the parser's unknown-duration result for unsupported or incomplete metadata rather than inventing elapsed capture time.
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var r = new BinaryReader(file))
                {
                    if (Path.GetExtension(path).Equals(".wav", StringComparison.OrdinalIgnoreCase))
                        return Wav(r);
                    Box box;
                    while (Next(r, file.Length, out box))
                    {
                        if (box.Type == "moov")
                            return Movie(r, box.End, video);
                        file.Position = box.End;
                    }
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
            catch (ArgumentException)
            {
            }

            return -1;
        }
    }
}
