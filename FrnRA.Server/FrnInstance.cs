using FrnRA.Common;
using FrnRA.Messages;
using FrnRA.Utils;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Server
{
    internal class FrnInstance
    {
        [Flags]
        public enum eUpdateSate
        {
            NoChange = 0,
            Name = 1 << 0,
            Client = 1 << 1,
            Url = 1 << 2,
            Files = 1 << 3,
            Camera = 1 << 4
        }

        public FrnInstance(string name, string client, string url, FrnClientKind kind, bool insecureTls, CameraConfig camera, string urlFile, List<FileEntry> files)
        {
            _Name = name;
            _Client = client;
            _Url = url;
            _Kind = kind;
            _InsecureTls = insecureTls;
            _Camera = camera;
            _Files = new ItemSyncObservableCollection<FileEntry>(files);
            UrlFile = urlFile;

            _Files.CollectionChanged += (s, e) =>
            {
                UpdateState |= eUpdateSate.Files;
            };
        }

        string _Name = "";
        string _Client = "";
        string _Url = "";
        FrnClientKind _Kind;
        bool _InsecureTls;
        CameraConfig _Camera = null;
        ItemSyncObservableCollection<FileEntry> _Files;

        public eUpdateSate UpdateState { get; set; } = eUpdateSate.NoChange;

        public void ClearState()
        {
            UpdateState = eUpdateSate.NoChange;
        }

        public string Name
        {
            get => _Name; set
            {
                if (_Name != value)
                {
                    _Name = value;
                    UpdateState |= eUpdateSate.Name;
                }
            }
        }
        public string Client
        {
            get
            {
                if (String.IsNullOrEmpty(_Client))
                    return Name;
                return _Client;
            }
            set
            {
                if (_Client != value)
                {
                    _Client = value;
                    UpdateState |= eUpdateSate.Client;
                }
            }
        }

        public FrnClientKind Kind
        {
            get => _Kind;
            set
            {
                if (_Kind != value)
                {
                    _Kind = value;
                    UpdateState |= eUpdateSate.Url;
                }
            }
        }

        public bool InsecureTls
        {
            get => _InsecureTls;
            set
            {
                if (_InsecureTls != value)
                {
                    _InsecureTls = value;
                    UpdateState |= eUpdateSate.Url;
                }
            }
        }

        public string URL
        {
            get => _Url; set
            {
                if (_Url != value)
                {
                    _Url = value;
                    UpdateState |= eUpdateSate.Url;
                }
            }
        }

        public CameraConfig Camera
        {
            get => _Camera; set
            {
                if (_Camera != value)
                {
                    _Camera = value;
                    UpdateState |= eUpdateSate.Camera;
                }
            }
        }

        public ItemSyncObservableCollection<FileEntry> Files
        {
            get => _Files; set
            {
                if (value != null &&
                    (_Files == null || !new HashSet<FileEntry>(_Files).SetEquals(value)))
                {
                    _Files = value;
                    _Files.CollectionChanged += (s, e) => UpdateState |= eUpdateSate.Files;
                    UpdateState |= eUpdateSate.Files;
                }
            }
        }

        public string UrlFile { get; protected set; } = "";

        public bool IsPathInNodeDomain(string candidatePath)
        {
            if (string.IsNullOrWhiteSpace(candidatePath))
                return false;

            // Normalizza solo i separatori (non risolve ..)
            static string NormalizeSeparators(string p) =>
                p.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);

            var basePath = NormalizeSeparators(Name);
            candidatePath = NormalizeSeparators(candidatePath);

            // Spezza in segmenti, ignorando "" e "."
            static List<string> Segments(string p)
            {
                return p.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)
                        .Where(s => s != ".")
                        .ToList();
            }

            var baseSegs = Segments(basePath);
            var candSegs = Segments(candidatePath);

            if (baseSegs.Count == 0) return false;
            if (candSegs.Count < baseSegs.Count) return false;

            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            for (int i = 0; i < baseSegs.Count; i++)
            {
                if (!string.Equals(baseSegs[i], candSegs[i], comparison))
                    return false;
            }

            return true;
        }

        public List<Abstract> Devices { get; set; } = new List<Abstract>();
    }
}