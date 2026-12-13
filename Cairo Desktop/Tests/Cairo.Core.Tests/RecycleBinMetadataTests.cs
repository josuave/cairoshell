using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Cairo.Core.RecycleBin;
using Xunit;

namespace Cairo.Core.Tests
{
    public class RecycleBinMetadataTests
    {
        private const string Bin = @"C:\$Recycle.Bin\S-1-5-21-1\";

        private static byte[] V2(string originalPath)
        {
            var path = Encoding.Unicode.GetBytes(originalPath + "\0");
            var data = new byte[28 + path.Length];
            BitConverter.GetBytes(2L).CopyTo(data, 0);
            BitConverter.GetBytes(1234L).CopyTo(data, 8);   // size
            BitConverter.GetBytes(0L).CopyTo(data, 16);     // deletion time
            BitConverter.GetBytes(originalPath.Length + 1).CopyTo(data, 24);
            path.CopyTo(data, 28);
            return data;
        }

        private static byte[] V1(string originalPath)
        {
            var data = new byte[24 + 520];
            BitConverter.GetBytes(1L).CopyTo(data, 0);
            Encoding.Unicode.GetBytes(originalPath).CopyTo(data, 24);
            return data;
        }

        [Theory]
        [InlineData(Bin + "$RABC123.txt", true)]
        [InlineData(Bin + "$RFOLDER\\", true)]
        [InlineData(Bin + "$IABC123.txt", false)]
        [InlineData(@"C:\Users\joe\$RABC123.txt", false)]
        [InlineData(Bin + "$R", false)]
        [InlineData(null, false)]
        public void IsRecycledItem(string path, bool expected) =>
            Assert.Equal(expected, RecycleBinMetadata.IsRecycledItem(path));

        [Fact]
        public void GetMetadataPath_swaps_R_for_I() =>
            Assert.Equal(Bin + "$IABC123.txt", RecycleBinMetadata.GetMetadataPath(Bin + "$RABC123.txt"));

        [Fact]
        public void GetMetadataPath_handles_trailing_slash_on_folders() =>
            Assert.Equal(Bin + "$IFOLDER", RecycleBinMetadata.GetMetadataPath(Bin + "$RFOLDER\\"));

        [Fact]
        public void ParseMetadata_v2() =>
            Assert.Equal(@"C:\Users\joe\report.docx", RecycleBinMetadata.ParseMetadata(V2(@"C:\Users\joe\report.docx")));

        [Fact]
        public void ParseMetadata_v1() =>
            Assert.Equal(@"C:\Users\joe\old.txt", RecycleBinMetadata.ParseMetadata(V1(@"C:\Users\joe\old.txt")));

        [Fact]
        public void ParseMetadata_rejects_unknown_version_and_short_data()
        {
            var data = V2(@"C:\a.txt");
            BitConverter.GetBytes(3L).CopyTo(data, 0);
            Assert.Null(RecycleBinMetadata.ParseMetadata(data));
            Assert.Null(RecycleBinMetadata.ParseMetadata(new byte[10]));
            Assert.Null(RecycleBinMetadata.ParseMetadata(null));
        }

        [Fact]
        public void ParseMetadata_v2_with_bogus_length_reads_to_end()
        {
            var data = V2(@"C:\a.txt");
            BitConverter.GetBytes(99999).CopyTo(data, 24);
            Assert.Equal(@"C:\a.txt", RecycleBinMetadata.ParseMetadata(data));
        }

        [Fact]
        public void GetOriginalName_takes_last_segment_of_folder_path() =>
            Assert.Equal("Photos", RecycleBinMetadata.GetOriginalName(V2(@"D:\Stuff\Photos\")));

        [Fact]
        public void GetOriginalName_rejects_drive_root() =>
            Assert.Null(RecycleBinMetadata.GetOriginalName(V2(@"C:")));

        [Fact]
        public void PlanDrop_restores_recycled_items_and_passes_others_through()
        {
            var meta = new Dictionary<string, byte[]>
            {
                [Bin + "$IAAA.txt"] = V2(@"C:\Users\joe\notes.txt"),
            };

            var plan = RecycleBinMetadata.PlanDrop(
                new[] { Bin + "$RAAA.txt", Bin + "$RBBB.txt", @"C:\temp\plain.txt" },
                @"C:\Users\joe\Desktop\",
                p => meta.TryGetValue(p, out var b) ? b : null);

            var step = Assert.Single(plan.Restores);
            Assert.Equal(Bin + "$RAAA.txt", step.Source);
            Assert.Equal(@"C:\Users\joe\Desktop\notes.txt", step.Destination);
            Assert.Equal(Bin + "$IAAA.txt", step.MetadataPath);

            // $RBBB has no metadata: falls back to the normal operation, as before.
            Assert.Equal(new[] { Bin + "$RBBB.txt", @"C:\temp\plain.txt" }, plan.Passthrough.ToArray());
        }

        [Fact]
        public void PlanDrop_never_reads_metadata_for_normal_files()
        {
            var plan = RecycleBinMetadata.PlanDrop(new[] { @"C:\temp\a.txt" }, @"C:\x", _ => throw new InvalidOperationException());
            Assert.Empty(plan.Restores);
        }
    }
}
