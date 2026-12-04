using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Server
{
    internal class FileEntry : INotifyPropertyChanged
    {

        internal enum eFileChange
        {
            NoChange = 0,
            Added = 1,
            Removed = 2,
            Modified = 3,
        }

        eFileChange _Info = eFileChange.NoChange;
        string _Path = "";

        public eFileChange Info
        {
            get => _Info;
            set
            {
                _Info = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Info)));
            }
        }

        public string Path
        {
            get => _Path;
            set
            {
                _Path = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Path)));
            }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        public override bool Equals(object obj)
        {
            return obj is FileEntry other &&
                   string.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
        }

        public override int GetHashCode()
        {
            return Path?.ToLowerInvariant().GetHashCode() ?? 0;
        }
    }

    internal class UpdatedFile : FileEntry
    {
        public string NewInstanceName { get; set; } = "";
        public bool Processed { get; set; } = false;
    }
}
