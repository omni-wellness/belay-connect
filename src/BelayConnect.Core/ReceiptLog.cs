using System.Text;
using System.Text.Json;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

/// <summary>
/// The endpoint's own signed, hash-linked record. Each receipt names the hash of the one before it, so a removed, changed
/// or reordered receipt breaks the chain; Belay keeps its own copy, so a truncated one is found at the next sync.
/// </summary>
public sealed class ReceiptLog
{
    public const string Genesis = "0000000000000000000000000000000000000000000000000000000000000000";
    private const string HeadKey = "receipt-head";
    private sealed record Head(long Seq, string Hash);

    private readonly Lock _gate = new();
    private readonly ISecretStore _store;
    private readonly string _path;
    private readonly string _endpointId;
    private readonly string _organizationId;
    private readonly Func<SigningKey> _key;
    private readonly List<(long Seq, SignedEnvelope Receipt)> _unsent = [];
    private Head _head;

    public ReceiptLog(ISecretStore store, string path, string endpointId, string organizationId, Func<SigningKey> key)
    {
        (_store, _path, _endpointId, _organizationId, _key) = (store, path, endpointId, organizationId, key);
        _head = store.Read(HeadKey) is { } bytes ? Wire.Decode<Head>(bytes) : new Head(0, Genesis);
        // The protected head and the file must agree. A file that does not reach the head was edited or lost.
        var (seq, hash) = Load();
        if (seq == _head.Seq + 1)
        {
            // Written to the file, then the power went before the head was: the file is one ahead and still links.
            _head = new Head(seq, hash);
            _store.Write(HeadKey, Wire.Encode(_head));
        }
        else if (seq != _head.Seq || hash != _head.Hash)
        {
            throw new ProtocolException("receipts_broken");
        }
    }

    public long Seq { get { lock (_gate) return _head.Seq; } }
    public string Hash { get { lock (_gate) return _head.Hash; } }

    public string Append(
        string @event, string code, long at, string? leaseId = null, string? commandHash = null, string? appId = null,
        string? action = null, string? approvalId = null, int? identifiersMatched = null, string? person = null)
    {
        lock (_gate)
        {
            var body = new ReceiptBody(
                1, _endpointId, _organizationId, _head.Seq + 1, _head.Hash, at, @event, code, leaseId, commandHash, appId, action,
                approvalId, identifiersMatched, person);
            var receipt = _key().Sign(Domains.Receipt, body);
            using (var file = new FileStream(_path, FileMode.Append, FileAccess.Write, FileShare.Read))
            {
                file.Write([.. Wire.Encode(receipt), (byte)'\n']);
                file.Flush(flushToDisk: true);
            }
            _head = new Head(body.Seq, Digests.Receipt(receipt));
            _store.Write(HeadKey, Wire.Encode(_head));
            _unsent.Add((body.Seq, receipt));
            return _head.Hash;
        }
    }

    public IReadOnlyList<SignedEnvelope> Unsent(int most = 200)
    {
        lock (_gate) return [.. _unsent.Take(most).Select(item => item.Receipt)];
    }

    /// <summary>Belay has kept everything up to here. The local file is still kept whole.</summary>
    public void Kept(long seq)
    {
        lock (_gate) _unsent.RemoveAll(item => item.Seq <= seq);
    }

    private (long Seq, string Hash) Load()
    {
        var (seq, hash) = (0L, Genesis);
        if (!File.Exists(_path)) return (seq, hash);
        foreach (var line in File.ReadLines(_path, Encoding.UTF8))
        {
            SignedEnvelope receipt;
            ReceiptBody body;
            try
            {
                receipt = Wire.Decode<SignedEnvelope>(Encoding.UTF8.GetBytes(line));
                body = Wire.Decode<ReceiptBody>(Wire.UnB64(receipt.Payload));
            }
            catch (ProtocolException)
            {
                throw new ProtocolException("receipts_broken");
            }
            if (body.Seq != seq + 1 || body.PreviousHash != hash) throw new ProtocolException("receipts_broken");
            (seq, hash) = (body.Seq, Digests.Receipt(receipt));
            _unsent.Add((seq, receipt));
        }
        return (seq, hash);
    }
}
