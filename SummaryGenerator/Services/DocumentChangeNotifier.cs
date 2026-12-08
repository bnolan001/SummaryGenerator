using System.Collections.Concurrent;
using System.Threading.Channels;
using SummaryGenerator.Models;

namespace SummaryGenerator.Services
{
    /// <summary>
    /// Publishes an in-process notification the instant a document is persisted so connected
    /// clients can push the new entry into the saved-document dropdown without waiting on a poll.
    /// </summary>
    public interface IDocumentChangeNotifier
    {
        /// <summary>Registers a new subscriber and returns a reader that yields documents as they are added.</summary>
        ChannelReader<DocumentListItem> Subscribe();

        /// <summary>Removes a subscriber (e.g. when its client disconnects) and completes its channel.</summary>
        void Unsubscribe(ChannelReader<DocumentListItem> reader);

        /// <summary>Broadcasts a newly persisted document to all current subscribers.</summary>
        void NotifyDocumentAdded(DocumentListItem document);
    }

    public class DocumentChangeNotifier : IDocumentChangeNotifier
    {
        private readonly ConcurrentDictionary<ChannelReader<DocumentListItem>, ChannelWriter<DocumentListItem>> _subscribers = new();

        public ChannelReader<DocumentListItem> Subscribe()
        {
            var channel = Channel.CreateUnbounded<DocumentListItem>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            _subscribers[channel.Reader] = channel.Writer;
            return channel.Reader;
        }

        public void Unsubscribe(ChannelReader<DocumentListItem> reader)
        {
            if (_subscribers.TryRemove(reader, out var writer))
            {
                writer.TryComplete();
            }
        }

        public void NotifyDocumentAdded(DocumentListItem document)
        {
            foreach (var writer in _subscribers.Values)
            {
                // Best-effort broadcast: an unbounded channel write never blocks/fails under normal conditions.
                writer.TryWrite(document);
            }
        }
    }
}
