using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FrnRA.Utils
{
    public class ItemSyncObservableCollection<T> : ObservableCollection<T>
        where T : System.ComponentModel.INotifyPropertyChanged
    {
        public ItemSyncObservableCollection()
        {
            CollectionChanged += OnCollectionChanged;
        }

        public ItemSyncObservableCollection(IEnumerable<T> collection) : base(collection)
        {
            CollectionChanged += OnCollectionChanged;
            foreach (T item in collection)
                item.PropertyChanged += OnItemPropertyChanged;
        }

        public ItemSyncObservableCollection(List<T> list) : base(list)
        {
            CollectionChanged += OnCollectionChanged;
            foreach (T item in list)
                item.PropertyChanged += OnItemPropertyChanged;
        }

        private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null)
            {
                foreach (T item in e.NewItems)
                    item.PropertyChanged += OnItemPropertyChanged;
            }

            if (e.OldItems != null)
            {
                foreach (T item in e.OldItems)
                    item.PropertyChanged -= OnItemPropertyChanged;
            }
        }

        private void OnItemPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            OnCollectionChanged(
                new NotifyCollectionChangedEventArgs(
                    NotifyCollectionChangedAction.Reset));
        }
    }
}
