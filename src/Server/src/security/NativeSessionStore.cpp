#include "security/NativeSessionStore.hpp"
#include "common/TransferLimits.hpp"
#include "common/SqliteChecked.hpp"

#include "ipc/PipeServer.hpp"
#include "security/PairingStore.hpp"

#include <algorithm>
#include <cctype>
#include <climits>
#include <iomanip>
#include <limits>
#include <memory>
#include <openssl/crypto.h>
#include <openssl/evp.h>
#include <openssl/hmac.h>
#include <openssl/rand.h>
#include <spdlog/spdlog.h>
#include <sstream>
#include <winsock2.h>
#include <ws2tcpip.h>
#include <iphlpapi.h>

using json = nlohmann::json;

namespace {
constexpr size_t MaxPairingRequests = 5;
constexpr size_t MaxTransferRequests = 10;
constexpr size_t MaxTransferFiles = lmt::TransferLimits::MaxQueuedFiles;
constexpr unsigned long long MaxFileBytes = lmt::TransferLimits::MaxFileBytes;
constexpr auto PairingLifetime = std::chrono::minutes(2);
constexpr auto TransferIdleLifetime = std::chrono::minutes(30);
constexpr auto TransferAbsoluteLifetime = std::chrono::hours(24);

void logNativeDiagnostic(const json& value) {
    // The payload is deliberately allow-listed at each call site. Never add
    // addresses, names, credentials, codes, pins, IDs, filenames, or manifests.
    spdlog::info("[native_windows_diagnostic] {}", value.dump());
    spdlog::default_logger()->flush();
}

std::string hmacHex(const std::string& key, const std::string& data) {
    unsigned char digest[EVP_MAX_MD_SIZE]{};
    unsigned int length = 0;
    if (!HMAC(EVP_sha256(), key.data(), static_cast<int>(key.size()),
            reinterpret_cast<const unsigned char*>(data.data()), data.size(),
            digest, &length)) {
        throw std::runtime_error("Unable to compute HMAC");
    }
    std::ostringstream output;
    output << std::hex << std::setfill('0');
    for (unsigned int index = 0; index < length; ++index) {
        output << std::setw(2) << static_cast<int>(digest[index]);
    }
    OPENSSL_cleanse(digest, sizeof(digest));
    return output.str();
}

std::string decodeHex(const std::string& value) {
    std::string output;
    output.reserve(value.size() / 2);
    for (size_t index = 0; index + 1 < value.size(); index += 2) {
        output.push_back(static_cast<char>(std::stoul(value.substr(index, 2), nullptr, 16)));
    }
    return output;
}

bool isLocalSubnetAddress(std::string ip) {
    if (ip.rfind("::ffff:", 0) == 0) ip = ip.substr(7);
    if (ip == "127.0.0.1" || ip == "::1") return true;
    IN_ADDR remote{};
    if (InetPtonA(AF_INET, ip.c_str(), &remote) != 1) return false;
    const uint32_t remoteHost = ntohl(remote.S_un.S_addr);
    const unsigned first = remoteHost >> 24;
    const unsigned second = (remoteHost >> 16) & 0xff;
    const bool privateAddress = first == 10 ||
        (first == 172 && second >= 16 && second <= 31) ||
        (first == 192 && second == 168) ||
        (first == 169 && second == 254);
    if (!privateAddress) return false;

    ULONG size = 0;
    GetAdaptersAddresses(AF_INET,
        GAA_FLAG_SKIP_DNS_SERVER | GAA_FLAG_SKIP_MULTICAST,
        nullptr, nullptr, &size);
    if (size == 0) return false;
    std::vector<unsigned char> storage(size);
    auto* adapters = reinterpret_cast<IP_ADAPTER_ADDRESSES*>(storage.data());
    if (GetAdaptersAddresses(AF_INET,
            GAA_FLAG_SKIP_DNS_SERVER | GAA_FLAG_SKIP_MULTICAST,
            nullptr, adapters, &size) != NO_ERROR) return false;
    for (auto* adapter = adapters; adapter; adapter = adapter->Next) {
        if (adapter->OperStatus != IfOperStatusUp ||
            adapter->IfType == IF_TYPE_SOFTWARE_LOOPBACK ||
            adapter->IfType == IF_TYPE_TUNNEL) continue;
        for (auto* address = adapter->FirstUnicastAddress; address;
             address = address->Next) {
            if (!address->Address.lpSockaddr ||
                address->Address.lpSockaddr->sa_family != AF_INET ||
                address->OnLinkPrefixLength > 32) continue;
            auto* local = reinterpret_cast<sockaddr_in*>(address->Address.lpSockaddr);
            const uint32_t localHost = ntohl(local->sin_addr.S_un.S_addr);
            const uint32_t mask = address->OnLinkPrefixLength == 0 ? 0 :
                0xffffffffu << (32 - address->OnLinkPrefixLength);
            if ((localHost & mask) == (remoteHost & mask)) return true;
        }
    }
    return false;
}
}

NativeSessionStore::NativeSessionStore(
    std::shared_ptr<PairingStore> pairingStore,
    std::shared_ptr<PipeServer> pipeServer,
    std::string serverId,
    std::string certificateFingerprint,
    std::string environment,
    std::function<std::chrono::steady_clock::time_point()> now)
    : m_pairingStore(std::move(pairingStore))
    , m_pipeServer(std::move(pipeServer))
    , m_serverId(std::move(serverId))
    , m_certificateFingerprint(std::move(certificateFingerprint))
    , m_environment(std::move(environment))
    , m_now(std::move(now))
    , m_grantMaster(randomHex(32)) {}

NativeSessionStore::~NativeSessionStore() {
    if (m_transferJournal) sqlite3_close(m_transferJournal);
    if (!m_grantMaster.empty()) {
        OPENSSL_cleanse(m_grantMaster.data(), m_grantMaster.size());
    }
}

void NativeSessionStore::openTransferJournal(const std::string& dbPath) {
    using namespace lmt::sqlite;
    sqlite3* raw = nullptr;
    const int opened = sqlite3_open(dbPath.c_str(), &raw);
    std::unique_ptr<sqlite3, decltype(&sqlite3_close)> db(raw, sqlite3_close);
    check(opened, "open Windows transfer journal");
    check(sqlite3_busy_timeout(db.get(), 5000), "set Windows transfer journal timeout");
    execute(db.get(), "PRAGMA foreign_keys=ON;", "enable journal foreign keys");
    execute(db.get(),
        "CREATE TABLE IF NOT EXISTS windows_transfers("
        "device_id TEXT NOT NULL, transfer_id TEXT NOT NULL, file_count INTEGER NOT NULL,"
        "total_bytes INTEGER NOT NULL, skip_duplicates INTEGER NOT NULL,"
        "outcome TEXT, updated_at INTEGER NOT NULL, PRIMARY KEY(device_id, transfer_id));"
        "CREATE TABLE IF NOT EXISTS windows_files("
        "device_id TEXT NOT NULL, transfer_id TEXT NOT NULL, file_id TEXT NOT NULL,"
        "ordinal INTEGER NOT NULL, name TEXT NOT NULL, size_bytes INTEGER NOT NULL,"
        "outcome TEXT, saved_name TEXT,"
        "PRIMARY KEY(device_id, transfer_id, file_id),"
        "FOREIGN KEY(device_id, transfer_id) REFERENCES windows_transfers(device_id, transfer_id)"
        " ON DELETE CASCADE);", "initialize Windows transfer journal");
    m_transferJournal = db.release();
}

void NativeSessionStore::journalSealedManifestLocked(const TransferRequest& transfer) {
    using namespace lmt::sqlite;
    Transaction transaction(m_transferJournal);
    execute(m_transferJournal, "DELETE FROM windows_transfers WHERE updated_at < unixepoch() - 604800;",
        "expire old Windows transfer records");
    Statement insert(m_transferJournal,
        "INSERT INTO windows_transfers(device_id,transfer_id,file_count,total_bytes,skip_duplicates,updated_at)"
        " VALUES(?,?,?,?,?,unixepoch());");
    insert.text(1, transfer.deviceId);
    insert.text(2, transfer.transferId);
    insert.integer64(3, static_cast<sqlite3_int64>(transfer.files.size()));
    insert.integer64(4, static_cast<sqlite3_int64>(transfer.totalBytes));
    insert.integer(5, transfer.skipExactDuplicates ? 1 : 0);
    insert.done();
    Statement file(m_transferJournal,
        "INSERT INTO windows_files(device_id,transfer_id,file_id,ordinal,name,size_bytes) VALUES(?,?,?,?,?,?);");
    for (size_t index = 0; index < transfer.files.size(); ++index) {
        const auto& row = transfer.files[index];
        file.text(1, transfer.deviceId);
        file.text(2, transfer.transferId);
        file.text(3, row.fileId);
        file.integer64(4, static_cast<sqlite3_int64>(index));
        file.text(5, row.name);
        file.integer64(6, static_cast<sqlite3_int64>(row.sizeBytes));
        file.done();
        file.reset();
    }
    transaction.commit();
}

NativeSessionStore::Result NativeSessionStore::error(
    int status, const std::string& code, const std::string& message,
    bool retryable) {
    return {status, json{{"error", code}, {"message", message},
        {"retryable", retryable}}};
}

std::string NativeSessionStore::randomHex(size_t bytes) {
    std::vector<unsigned char> buffer(bytes);
    if (RAND_bytes(buffer.data(), static_cast<int>(buffer.size())) != 1) {
        throw std::runtime_error("Secure random generation failed");
    }
    std::ostringstream output;
    output << std::hex << std::setfill('0');
    for (unsigned char value : buffer) output << std::setw(2) << static_cast<int>(value);
    OPENSSL_cleanse(buffer.data(), buffer.size());
    return output.str();
}

std::string NativeSessionStore::sha256Hex(const std::string& value) {
    unsigned char digest[EVP_MAX_MD_SIZE]{};
    unsigned int length = 0;
    std::unique_ptr<EVP_MD_CTX, decltype(&EVP_MD_CTX_free)> context(
        EVP_MD_CTX_new(), EVP_MD_CTX_free);
    if (!context || EVP_DigestInit_ex(context.get(), EVP_sha256(), nullptr) != 1 ||
        EVP_DigestUpdate(context.get(), value.data(), value.size()) != 1 ||
        EVP_DigestFinal_ex(context.get(), digest, &length) != 1) {
        throw std::runtime_error("Unable to compute SHA-256");
    }
    std::ostringstream output;
    output << std::hex << std::setfill('0');
    for (unsigned int index = 0; index < length; ++index) {
        output << std::setw(2) << static_cast<int>(digest[index]);
    }
    OPENSSL_cleanse(digest, sizeof(digest));
    return output.str();
}

bool NativeSessionStore::constantTimeEqual(
    const std::string& left, const std::string& right) {
    return left.size() == right.size() && !left.empty() &&
        CRYPTO_memcmp(left.data(), right.data(), left.size()) == 0;
}

bool NativeSessionStore::isHex(const std::string& value, size_t length) {
    return value.size() == length &&
        std::all_of(value.begin(), value.end(), [](unsigned char character) {
            return std::isxdigit(character) != 0;
        });
}

bool NativeSessionStore::isSafeIdentifier(
    const std::string& value, size_t maxLength) {
    return !value.empty() && value.size() <= maxLength &&
        std::all_of(value.begin(), value.end(), [](unsigned char character) {
            return std::isalnum(character) != 0 || character == '-' ||
                character == '_' || character == '.';
        });
}

void NativeSessionStore::appendCanonical(
    std::string& output, const std::string& value) {
    const uint32_t length = static_cast<uint32_t>(value.size());
    output.push_back(static_cast<char>((length >> 24) & 0xff));
    output.push_back(static_cast<char>((length >> 16) & 0xff));
    output.push_back(static_cast<char>((length >> 8) & 0xff));
    output.push_back(static_cast<char>(length & 0xff));
    output.append(value);
}

std::string NativeSessionStore::computeSecurityCode(
    const std::string& environment, const std::string& serverId,
    const std::string& fingerprint, const std::string& clientId,
    const std::string& clientNonce, const std::string& requestId) {
    std::string canonical;
    for (const auto* value : {"LMT-WINDOWS-PAIR-V1", environment.c_str(),
            serverId.c_str(), fingerprint.c_str(), clientId.c_str(),
            clientNonce.c_str(), requestId.c_str()}) {
        appendCanonical(canonical, value);
    }
    const std::string digest = sha256Hex(canonical);
    const uint32_t prefix = static_cast<uint32_t>(std::stoul(digest.substr(0, 8), nullptr, 16));
    const uint32_t numeric = prefix % 100000000U;
    std::ostringstream code;
    code << std::setw(8) << std::setfill('0') << numeric;
    const std::string raw = code.str();
    return raw.substr(0, 4) + " " + raw.substr(4);
}

std::string NativeSessionStore::confirmationProof(
    const std::string& credential, const std::string& requestId,
    const std::string& clientNonce) {
    std::string canonical;
    appendCanonical(canonical, "LMT-WINDOWS-PAIR-CONFIRM-V1");
    appendCanonical(canonical, requestId);
    appendCanonical(canonical, clientNonce);
    std::string key = decodeHex(credential);
    const std::string proof = hmacHex(key, canonical);
    OPENSSL_cleanse(key.data(), key.size());
    return proof;
}

void NativeSessionStore::beginPairingWindow() {
    std::lock_guard lock(m_mutex);
    m_pairingWindowExpiresAt = m_now() + PairingLifetime;
    logNativeDiagnostic(json{{"event", "pairing_window_opened"}});
}

void NativeSessionStore::endPairingWindow() {
    std::lock_guard lock(m_mutex);
    m_pairingWindowExpiresAt = {};
    logNativeDiagnostic(json{{"event", "pairing_window_closed"}});
}

bool NativeSessionStore::pairingAvailable() const {
    std::lock_guard lock(m_mutex);
    return m_now() < m_pairingWindowExpiresAt;
}

json NativeSessionStore::identity() const {
    return json{
        {"protocolVersion", 1},
        {"manifestVersion", m_transferJournal ? 2 : 1},
        {"serverId", m_serverId},
        {"environment", m_environment},
        {"certificateFingerprint", m_certificateFingerprint},
        {"pairingAvailable", pairingAvailable()}
    };
}

void NativeSessionStore::pruneLocked() {
    const auto now = m_now();
    for (auto it = m_pairings.begin(); it != m_pairings.end();) {
        if (now >= it->second.expiresAt) {
            if (it->second.state == PairState::Pending ||
                it->second.state == PairState::SenderConfirmed ||
                it->second.state == PairState::ReceiverConfirmed) {
                logNativeDiagnostic(json{{"event", "pairing_expired"}});
            }
            it = m_pairings.erase(it);
        } else ++it;
    }
    for (auto it = m_transfers.begin(); it != m_transfers.end();) {
        const bool pendingExpired = (it->second.state == TransferState::Draft ||
            it->second.state == TransferState::Pending ||
            it->second.state == TransferState::Denied) &&
            now > it->second.expiresAt;
        const bool activeExpired = it->second.state == TransferState::Approved &&
            (now - it->second.lastActivity > TransferIdleLifetime ||
             now - it->second.createdAt > TransferAbsoluteLifetime);
        if (pendingExpired || activeExpired ||
            it->second.state == TransferState::Cancelled) {
            if (pendingExpired || activeExpired) {
                logNativeDiagnostic(json{{"event", "transfer_expired"}});
            }
            it = m_transfers.erase(it);
        } else ++it;
    }
    for (auto& attempts : m_pairingAttempts) {
        attempts.second.erase(std::remove_if(attempts.second.begin(), attempts.second.end(),
            [now](auto time) { return now - time > std::chrono::minutes(10); }),
            attempts.second.end());
    }
}

bool NativeSessionStore::pairingRateLimitedLocked(const std::string& ip) {
    auto& attempts = m_pairingAttempts[ip];
    if (attempts.size() >= 5) return true;
    attempts.push_back(m_now());
    return false;
}

NativeSessionStore::Result NativeSessionStore::requestPairing(
    const json& body, const std::string& ip) {
    const std::string environment = body.value("environment", "");
    const std::string serverId = body.value("serverId", "");
    const std::string deviceId = body.value("clientId", "");
    const std::string deviceName = body.value("clientName", "Windows computer");
    const std::string nonce = body.value("clientNonce", "");
    const std::string credential = body.value("credential", "");
    if (!isLocalSubnetAddress(ip)) {
        return error(403, "source_not_local",
            "Windows pairing is limited to this computer's local subnets.");
    }
    if (body.value("protocolVersion", 0) != 1 || environment != m_environment ||
        serverId != m_serverId || !isSafeIdentifier(deviceId, 128) ||
        deviceName.empty() || deviceName.size() > 128 ||
        !isHex(nonce, 64) || !isHex(credential, 64)) {
        return error(400, "invalid_pairing_request", "The pairing request is invalid.");
    }

    std::unique_lock lock(m_mutex);
    pruneLocked();
    if (m_now() >= m_pairingWindowExpiresAt) {
        return error(403, "pairing_window_closed",
            "Windows pairing is not currently enabled.");
    }
    if (std::count_if(m_pairings.begin(), m_pairings.end(), [](const auto& item) {
            return isActivePairingState(item.second.state);
        }) >= MaxPairingRequests ||
        std::any_of(m_pairings.begin(), m_pairings.end(), [&](const auto& item) {
            return item.second.deviceId == deviceId &&
                isActivePairingState(item.second.state);
        })) {
        return error(409, "pairing_already_pending",
            "A pairing request for this computer is already pending.");
    }
    if (pairingRateLimitedLocked(ip)) {
        return error(429, "pairing_rate_limited",
            "Too many pairing requests. Try again later.", true);
    }

    // Terminal results remain observable to the original request, but they do
    // not own an active slot. Starting a fresh attempt from the same installed
    // client retires its previous terminal result immediately.
    for (auto item = m_pairings.begin(); item != m_pairings.end();) {
        if (item->second.deviceId == deviceId &&
            !isActivePairingState(item->second.state)) {
            item = m_pairings.erase(item);
        } else {
            ++item;
        }
    }
    if (m_pairings.size() >= MaxPairingRequests * 4) {
        auto oldestTerminal = m_pairings.end();
        for (auto item = m_pairings.begin(); item != m_pairings.end(); ++item) {
            if (!isActivePairingState(item->second.state) &&
                (oldestTerminal == m_pairings.end() ||
                 item->second.expiresAt < oldestTerminal->second.expiresAt)) {
                oldestTerminal = item;
            }
        }
        if (oldestTerminal != m_pairings.end()) m_pairings.erase(oldestTerminal);
    }

    PairingRequest request;
    request.requestId = randomHex(16);
    request.deviceId = deviceId;
    request.deviceName = deviceName;
    request.ip = ip;
    request.clientNonce = nonce;
    request.credentialHash = sha256Hex(credential);
    request.expectedProof = confirmationProof(credential, request.requestId, nonce);
    request.securityCode = computeSecurityCode(m_environment, m_serverId,
        m_certificateFingerprint, deviceId, nonce, request.requestId);
    request.expiresAt = m_now() + PairingLifetime;
    const std::string requestId = request.requestId;
    const json notification = {
        {"requestId", request.requestId},
        {"deviceId", request.deviceId},
        {"deviceName", request.deviceName},
        {"ip", request.ip},
        {"securityCode", request.securityCode}
    };
    m_pairings.emplace(requestId, std::move(request));
    logNativeDiagnostic(json{{"event", "pairing_requested"}});
    lock.unlock();
    if (m_pipeServer) {
        m_pipeServer->sendNativePairingRequest(notification.dump());
    }
    return {202, json{{"requestId", requestId}, {"status", "pending"},
        {"expiresInSeconds", 120}, {"environment", m_environment}}};
}

NativeSessionStore::Result NativeSessionStore::confirmPairing(
    const std::string& requestId, const json& body) {
    const std::string proof = body.value("proof", "");
    std::unique_lock lock(m_mutex);
    pruneLocked();
    auto item = m_pairings.find(requestId);
    if (item == m_pairings.end()) {
        return error(404, "pairing_request_expired", "The pairing request has expired.");
    }
    if (item->second.state == PairState::Denied) {
        return error(403, "pairing_confirmation_rejected",
            "The receiver declined the pairing request.");
    }
    if (!constantTimeEqual(proof, item->second.expectedProof)) {
        if (isActivePairingState(item->second.state))
            item->second.state = PairState::Denied;
        return error(403, "pairing_confirmation_rejected",
            "The pairing confirmation was rejected.");
    }
    if (item->second.state == PairState::ReceiverConfirmed) {
        if (!m_pairingStore->trustCredentialHash(item->second.deviceId,
                item->second.deviceName, item->second.credentialHash,
                item->second.ip, "windows", "approval_required")) {
            return error(500, "pairing_persistence_failed",
                "The receiver could not save the trusted computer.");
        }
        item->second.state = PairState::Approved;
        logNativeDiagnostic(json{{"event", "pairing_approved"}});
        if (m_pipeServer) m_pipeServer->sendNativePairingComplete(item->second.deviceName);
    } else if (item->second.state == PairState::Pending) {
        item->second.state = PairState::SenderConfirmed;
    }
    logNativeDiagnostic(json{{"event", "pairing_confirmed"}});
    const bool approved = item->second.state == PairState::Approved;
    lock.unlock();
    if (approved && m_pipeServer)
        m_pipeServer->sendTrustedDevices(m_pairingStore->devicesJson());
    return {200, json{
        {"status", approved
            ? "approved" : "confirmed"},
        {"environment", m_environment}}};
}

NativeSessionStore::Result NativeSessionStore::pairingStatus(
    const std::string& requestId, const json& body) {
    const std::string deviceId = body.value("clientId", "");
    const std::string credential = body.value("credential", "");
    std::lock_guard lock(m_mutex);
    pruneLocked();
    auto item = m_pairings.find(requestId);
    if (item == m_pairings.end() || item->second.deviceId != deviceId ||
        !constantTimeEqual(item->second.credentialHash, sha256Hex(credential))) {
        return error(404, "pairing_request_expired", "The pairing request has expired.");
    }
    const char* status = item->second.state == PairState::Approved ? "approved" :
        item->second.state == PairState::Denied ? "denied" : "pending";
    return {item->second.state == PairState::Denied ? 403 : 200,
        json{{"status", status}, {"environment", m_environment}}};
}

bool NativeSessionStore::approvePairing(const std::string& requestId) {
    std::lock_guard lock(m_mutex);
    pruneLocked();
    auto item = m_pairings.find(requestId);
    if (item == m_pairings.end() || item->second.state == PairState::Denied) return false;
    if (item->second.state == PairState::Pending) {
        item->second.state = PairState::ReceiverConfirmed;
        return true;
    }
    if (item->second.state == PairState::ReceiverConfirmed ||
        item->second.state == PairState::Approved) return true;
    if (item->second.state != PairState::SenderConfirmed) return false;
    if (!m_pairingStore->trustCredentialHash(item->second.deviceId,
            item->second.deviceName, item->second.credentialHash, item->second.ip,
            "windows", "approval_required")) return false;
    item->second.state = PairState::Approved;
    logNativeDiagnostic(json{{"event", "pairing_approved"}});
    if (m_pipeServer) m_pipeServer->sendNativePairingComplete(item->second.deviceName);
    return true;
}

bool NativeSessionStore::isActivePairingState(PairState state) {
    return state == PairState::Pending ||
        state == PairState::SenderConfirmed ||
        state == PairState::ReceiverConfirmed;
}

bool NativeSessionStore::denyPairing(const std::string& requestId) {
    std::lock_guard lock(m_mutex);
    pruneLocked();
    auto item = m_pairings.find(requestId);
    if (item == m_pairings.end()) return false;
    if (item->second.state == PairState::Approved) return false;
    if (item->second.state == PairState::Denied) return true;
    item->second.state = PairState::Denied;
    logNativeDiagnostic(json{{"event", "pairing_denied"}});
    return true;
}

NativeSessionStore::Result NativeSessionStore::revokeCurrentDevice(
    const std::string& credential, const std::string& ip) {
    if (!isLocalSubnetAddress(ip)) {
        return error(403, "source_not_local",
            "Windows unpairing is limited to this computer's local subnets.");
    }
    // Serialize credential lookup, persistent revocation and session cleanup
    // with confirmation/re-pairing. Never revoke a replacement credential.
    std::unique_lock lock(m_mutex);
    const auto device = m_pairingStore->findDeviceByCredential(credential);
    if (!device || device->clientType != "windows" ||
        device->authorizationMode != "approval_required") {
        return error(401, "credential_rejected",
            "The trusted-device credential was rejected.");
    }
    if (!m_pairingStore->revoke(device->id)) {
        return error(401, "credential_rejected",
            "The trusted-device credential was rejected.");
    }
    revokeDeviceLocked(device->id);
    lock.unlock();
    if (m_pipeServer) {
        m_pipeServer->sendTrustedDevices(m_pairingStore->devicesJson());
    }
    return {200, json{{"ok", true}, {"status", "unpaired"}}};
}

NativeSessionStore::Result NativeSessionStore::requestTransfer(
    const json& body, const std::string& credential, const std::string& ip) {
    if (!isLocalSubnetAddress(ip)) {
        return error(403, "source_not_local",
            "Native Windows transfer is limited to local subnets.");
    }
    std::lock_guard lock(m_mutex);
    auto device = m_pairingStore->findDeviceByCredential(credential);
    if (!device || device->clientType != "windows" ||
        device->authorizationMode != "approval_required") {
        return error(401, "credential_rejected", "The trusted-device credential was rejected.");
    }
    const std::string clientSessionId = body.value("clientSessionId", "");
    if (body.value("protocolVersion", 0) != 1 ||
        clientSessionId.size() != 36 || clientSessionId.rfind("win-", 0) != 0 ||
        !isHex(clientSessionId.substr(4), 32) ||
        !body.contains("files") || !body["files"].is_array() ||
        body["files"].empty() || body["files"].size() > MaxTransferFiles) {
        return error(400, "invalid_transfer_request", "The transfer manifest is invalid.");
    }

    TransferRequest request;
    request.requestId = randomHex(16);
    request.transferId = clientSessionId.substr(4);
    request.deviceId = device->id;
    request.deviceName = device->name;
    request.ip = ip;
    request.skipExactDuplicates = body.value("skipExactDuplicates", true);
    unsigned long long totalBytes = 0;
    for (const auto& value : body["files"]) {
        TransferFile file{value.value("fileId", ""), value.value("name", ""),
            value.value("sizeBytes", 0ULL), false};
        if (!isSafeIdentifier(file.fileId, 128) ||
            file.fileId.rfind(clientSessionId + "-", 0) != 0 || file.name.empty() ||
            file.name.size() > 200 || file.sizeBytes == 0 || file.sizeBytes > MaxFileBytes ||
            totalBytes > std::numeric_limits<unsigned long long>::max() - file.sizeBytes ||
            std::any_of(request.files.begin(), request.files.end(), [&](const auto& existing) {
                return existing.fileId == file.fileId;
            })) {
            return error(400, "invalid_transfer_manifest", "A transfer file entry is invalid.");
        }
        totalBytes += file.sizeBytes;
        request.files.push_back(std::move(file));
    }

    pruneLocked();
    // Terminal denial stays observable until expiry but does not consume an
    // active slot. Bound retained history separately below.
    if (std::count_if(m_transfers.begin(), m_transfers.end(), [](const auto& item) {
            return item.second.state == TransferState::Draft ||
                item.second.state == TransferState::Pending ||
                item.second.state == TransferState::Approved;
        }) >= MaxTransferRequests ||
        std::any_of(m_transfers.begin(), m_transfers.end(), [&](const auto& item) {
            return item.second.deviceId == device->id &&
                item.second.state == TransferState::Pending;
        })) {
        return error(409, "transfer_already_pending",
            "A transfer request from this computer is already pending.");
    }
    request.createdAt = request.lastActivity = m_now();
    if (m_transfers.size() >= MaxTransferRequests * 4) {
        auto oldest = m_transfers.end();
        for (auto it = m_transfers.begin(); it != m_transfers.end(); ++it) {
            if (it->second.state == TransferState::Denied &&
                (oldest == m_transfers.end() || it->second.createdAt < oldest->second.createdAt)) oldest = it;
        }
        if (oldest != m_transfers.end()) m_transfers.erase(oldest);
    }
    request.expiresAt = request.createdAt + PairingLifetime;
    std::string tokenMaterial;
    appendCanonical(tokenMaterial, "LMT-WINDOWS-TRANSFER-GRANT-V1");
    appendCanonical(tokenMaterial, request.requestId);
    appendCanonical(tokenMaterial, request.transferId);
    appendCanonical(tokenMaterial, request.deviceId);
    const std::string token = hmacHex(m_grantMaster, tokenMaterial);
    request.tokenHash = sha256Hex(token);
    const std::string requestId = request.requestId;
    const std::string transferId = request.transferId;
    request.totalBytes = totalBytes;
    for (size_t index = 0; index < request.files.size(); ++index)
        request.fileIndices.emplace(request.files[index].fileId, index);
    auto inserted = m_transfers.emplace(requestId, std::move(request)).first;
    submitApprovalLocked(inserted->second);
    return {202, json{{"requestId", requestId}, {"transferId", transferId},
        {"status", "pending"}, {"expiresInSeconds", 120}}};
}

void NativeSessionStore::submitApprovalLocked(TransferRequest& request) {
    json names = json::array();
    const size_t displayed = request.paged ? std::min<size_t>(5, request.files.size()) : request.files.size();
    for (size_t index = 0; index < displayed; ++index) {
        auto displayName = request.files[index].name;
        for (auto& ch : displayName) if (static_cast<unsigned char>(ch) < 32) ch = ' ';
        names.push_back(std::move(displayName));
    }
    const std::string displaySummary = json{
            {"requestId", request.requestId}, {"deviceId", request.deviceId},
            {"deviceName", request.deviceName}, {"ip", request.ip},
            {"fileCount", request.files.size()}, {"totalBytes", request.totalBytes},
            {request.paged ? "sampleNames" : "fileNames", std::move(names)}
        }.dump();
    logNativeDiagnostic(json{{"event", "transfer_requested"},
        {"fileCount", request.files.size()}, {"totalBytes", request.totalBytes}});
    // Publish only after the request is addressable by an immediate GUI
    // approval command. The pipe consumer may respond before this HTTP request
    // has returned to the sender.
    if (!m_pipeServer) return;
    if (request.paged) {
        for (size_t start = 0; start < request.files.size(); start += 256) {
            json page = json::array();
            for (size_t i = start; i < std::min(start + 256, request.files.size()); ++i)
                page.push_back(json::array({request.files[i].name, "pending", request.files[i].sizeBytes}));
            m_pipeServer->sendControlResponse("native_file_page", json{
                {"requestId", request.requestId}, {"offset", start}, {"files", std::move(page)}
            }.dump());
        }
    }
    m_pipeServer->sendNativeTransferRequest(displaySummary);
}

NativeSessionStore::Result NativeSessionStore::stageTransfer(
    const json& body, const std::string& credential, const std::string& ip) {
    constexpr size_t MaxPagedFiles = 10'000;
    constexpr size_t MaxPageFiles = 128;
    if (!isLocalSubnetAddress(ip)) return error(403, "source_not_local", "Use a local network.");
    std::lock_guard lock(m_mutex);
    auto device = m_pairingStore->findDeviceByCredential(credential);
    if (!device || device->clientType != "windows" ||
        device->authorizationMode != "approval_required")
        return error(401, "credential_rejected", "The trusted-device credential was rejected.");
    if (!m_transferJournal)
        return error(503, "transfer_journal_unavailable", "The Windows transfer journal is unavailable.");

    const auto session = body.value("clientSessionId", "");
    if (session.size() != 36 || session.rfind("win-", 0) != 0 || !isHex(session.substr(4), 32))
        return error(400, "invalid_transfer_request", "The transfer identity is invalid.");
    const auto operation = body.value("operation", "");
    const auto transferId = session.substr(4);
    if (operation == "inspect") {
        lmt::sqlite::Statement read(m_transferJournal,
            "SELECT t.file_count,t.total_bytes,t.outcome,"
            "count(CASE WHEN f.outcome='received' THEN 1 END),"
            "count(CASE WHEN f.outcome='skipped' THEN 1 END),"
            "coalesce(sum(CASE WHEN f.outcome='received' THEN f.size_bytes ELSE 0 END),0)"
            " FROM windows_transfers t JOIN windows_files f USING(device_id,transfer_id)"
            " WHERE t.device_id=? AND t.transfer_id=? GROUP BY t.device_id,t.transfer_id;");
        read.text(1, device->id);
        read.text(2, transferId);
        if (read.step() != SQLITE_ROW)
            return error(404, "transfer_request_expired", "The transfer record is unavailable.");
        const auto outcome = reinterpret_cast<const char*>(sqlite3_column_text(read.get(), 2));
        return {200, json{{"fileCount", sqlite3_column_int64(read.get(), 0)},
            {"totalBytes", sqlite3_column_int64(read.get(), 1)},
            {"outcome", outcome ? json(outcome) : json(nullptr)},
            {"received", sqlite3_column_int64(read.get(), 3)},
            {"skipped", sqlite3_column_int64(read.get(), 4)},
            {"savedBytes", sqlite3_column_int64(read.get(), 5)}}};
    }
    pruneLocked();
    auto item = std::find_if(m_transfers.begin(), m_transfers.end(), [&](const auto& existing) {
        return existing.second.paged && existing.second.deviceId == device->id &&
            existing.second.transferId == session.substr(4);
    });

    if (operation == "create") {
        const auto count = body.value("fileCount", size_t{0});
        const auto skip = body.value("skipExactDuplicates", true);
        if (count == 0 || count > MaxPagedFiles)
            return error(400, "invalid_transfer_manifest", "The selected file count exceeds the receiver limit.");
        if (item == m_transfers.end()) {
            lmt::sqlite::Statement record(m_transferJournal,
                "SELECT 1 FROM windows_transfers WHERE device_id=? AND transfer_id=?;");
            record.text(1, device->id);
            record.text(2, transferId);
            if (record.step() == SQLITE_ROW)
                return error(409, "transfer_already_recorded", "A sealed transfer already uses this identity.");
            if (m_transfers.size() >= MaxTransferRequests * 4 ||
                std::count_if(m_transfers.begin(), m_transfers.end(), [](const auto& entry) {
                    const auto state = entry.second.state;
                    return state == TransferState::Draft || state == TransferState::Pending ||
                        state == TransferState::Approved;
                }) >= MaxTransferRequests)
                return error(409, "transfer_limit", "The receiver is busy with other transfers.");
            TransferRequest draft;
            draft.requestId = randomHex(16);
            draft.transferId = session.substr(4);
            draft.deviceId = device->id;
            draft.deviceName = device->name;
            draft.ip = ip;
            draft.expectedFiles = count;
            draft.paged = true;
            draft.state = TransferState::Draft;
            draft.skipExactDuplicates = skip;
            draft.createdAt = draft.lastActivity = m_now();
            draft.expiresAt = m_now() + PairingLifetime;
            auto requestId = draft.requestId;
            item = m_transfers.emplace(requestId, std::move(draft)).first;
        }
        if (item->second.expectedFiles != count || item->second.skipExactDuplicates != skip)
            return error(409, "manifest_changed", "The manifest changed. Start a new transfer.");
        return {200, json{{"nextOffset", item->second.files.size()}}};
    }
    if (item == m_transfers.end()) return error(404, "transfer_request_expired", "The draft has expired.");
    auto& draft = item->second;
    if (operation == "seal") {
        if (draft.files.size() != draft.expectedFiles)
            return error(409, "manifest_incomplete", "The receiver is still missing manifest pages.");
        if (draft.state == TransferState::Draft) {
            if (std::any_of(m_transfers.begin(), m_transfers.end(), [&](const auto& entry) {
                return entry.second.deviceId == device->id && entry.second.state == TransferState::Pending;
            })) return error(409, "transfer_already_pending", "Another approval is pending for this computer.");
            journalSealedManifestLocked(draft);
            draft.state = TransferState::Pending;
            draft.expiresAt = m_now() + PairingLifetime;
            std::string material;
            appendCanonical(material, "LMT-WINDOWS-TRANSFER-GRANT-V1");
            appendCanonical(material, draft.requestId);
            appendCanonical(material, draft.transferId);
            appendCanonical(material, draft.deviceId);
            draft.tokenHash = sha256Hex(hmacHex(m_grantMaster, material));
            submitApprovalLocked(draft);
        }
        return {202, json{{"requestId", draft.requestId}, {"transferId", draft.transferId}}};
    }

    if (operation != "append" || !body.contains("files") || !body["files"].is_array() ||
        body["files"].empty() || body["files"].size() > MaxPageFiles)
        return error(400, "invalid_manifest_page", "The manifest page is invalid.");
    const size_t offset = body.value("offset", std::numeric_limits<size_t>::max());
    if (offset > draft.files.size() || body["files"].size() > draft.expectedFiles - offset)
        return error(409, "invalid_manifest_offset", "Send the next manifest page in order.");
    const bool replay = offset < draft.files.size();
    if ((!replay && draft.state != TransferState::Draft) ||
        (replay && body["files"].size() > draft.files.size() - offset))
        return error(409, "manifest_changed", "This manifest page cannot be changed.");

    std::vector<TransferFile> page;
    unsigned long long bytes = 0;
    for (const auto& value : body["files"]) {
        TransferFile file{value.value("fileId", ""), value.value("name", ""),
            value.value("sizeBytes", 0ULL)};
        if (!isSafeIdentifier(file.fileId, 128) || file.fileId.rfind(session + "-", 0) != 0 ||
            file.name.empty() || file.name.size() > 200 || file.sizeBytes == 0 || file.sizeBytes > MaxFileBytes)
            return error(400, "invalid_transfer_manifest", "A transfer file entry is invalid.");
        if (replay) {
            const auto& existing = draft.files[offset + page.size()];
            if (existing.fileId != file.fileId || existing.name != file.name || existing.sizeBytes != file.sizeBytes)
                return error(409, "manifest_changed", "A previously submitted page changed.");
        } else if (draft.fileIndices.find(file.fileId) != draft.fileIndices.end() ||
            std::any_of(page.begin(), page.end(), [&](const auto& entry) { return entry.fileId == file.fileId; })) {
            return error(400, "invalid_transfer_manifest", "The manifest contains duplicate file IDs.");
        }
        bytes += file.sizeBytes;
        page.push_back(std::move(file));
    }
    if (!replay) {
        for (auto& file : page) {
            draft.fileIndices.emplace(file.fileId, draft.files.size());
            draft.files.push_back(std::move(file));
        }
        draft.totalBytes += bytes;
        draft.expiresAt = m_now() + PairingLifetime;
    }
    return {200, json{{"nextOffset", draft.files.size()}}};
}

std::optional<std::string> NativeSessionStore::transferTokenLocked(
    const TransferRequest& transfer) const {
    std::string material;
    appendCanonical(material, "LMT-WINDOWS-TRANSFER-GRANT-V1");
    appendCanonical(material, transfer.requestId);
    appendCanonical(material, transfer.transferId);
    appendCanonical(material, transfer.deviceId);
    const std::string token = hmacHex(m_grantMaster, material);
    return constantTimeEqual(sha256Hex(token), transfer.tokenHash)
        ? std::optional<std::string>(token) : std::nullopt;
}

NativeSessionStore::Result NativeSessionStore::transferStatus(
    const std::string& requestId, const std::string& credential) {
    std::lock_guard lock(m_mutex);
    auto device = m_pairingStore->findDeviceByCredential(credential);
    if (!device) return error(401, "credential_rejected", "The trusted-device credential was rejected.");
    pruneLocked();
    auto item = m_transfers.find(requestId);
    if (item == m_transfers.end() || item->second.deviceId != device->id) {
        return error(404, "transfer_request_expired", "The transfer request has expired.");
    }
    if (item->second.state == TransferState::Denied) {
        return error(403, "transfer_denied", "The receiver declined the transfer.");
    }
    if (item->second.state != TransferState::Approved) {
        return {200, json{{"status", "pending"}}};
    }
    auto token = transferTokenLocked(item->second);
    if (!token) return error(500, "grant_unavailable", "The transfer grant is unavailable.");
    return {200, json{{"status", "approved"},
        {"transferId", item->second.transferId}, {"token", *token}}};
}

bool NativeSessionStore::approveTransfer(const std::string& requestId) {
    std::lock_guard lock(m_mutex);
    pruneLocked();
    auto item = m_transfers.find(requestId);
    if (item == m_transfers.end() || item->second.state != TransferState::Pending) return false;
    item->second.state = TransferState::Approved;
    item->second.lastActivity = m_now();
    logNativeDiagnostic(json{{"event", "transfer_approved"}});
    return true;
}

bool NativeSessionStore::denyTransfer(const std::string& requestId) {
    std::lock_guard lock(m_mutex);
    auto item = m_transfers.find(requestId);
    if (item == m_transfers.end()) return false;
    item->second.state = TransferState::Denied;
    logNativeDiagnostic(json{{"event", "transfer_denied"}});
    return true;
}

bool NativeSessionStore::authorizeTransfer(
    const std::string& token, const std::string& transferId) {
    if (!isHex(token, 64) || !isHex(transferId, 32)) return false;
    std::lock_guard lock(m_mutex);
    pruneLocked();
    auto item = std::find_if(m_transfers.begin(), m_transfers.end(), [&](const auto& value) {
        return value.second.transferId == transferId &&
            value.second.state == TransferState::Approved &&
            constantTimeEqual(value.second.tokenHash, sha256Hex(token));
    });
    if (item == m_transfers.end()) return false;
    item->second.lastActivity = m_now();
    return true;
}

bool NativeSessionStore::authorizeFile(
    const std::string& token, const std::string& transferId,
    const std::string& fileId, const std::string& name,
    unsigned long long sizeBytes, bool skipExactDuplicates) {
    std::lock_guard lock(m_mutex);
    pruneLocked();
    auto transfer = std::find_if(m_transfers.begin(), m_transfers.end(), [&](const auto& value) {
        return value.second.transferId == transferId &&
            value.second.state == TransferState::Approved &&
            constantTimeEqual(value.second.tokenHash, sha256Hex(token));
    });
    if (transfer == m_transfers.end() ||
        transfer->second.skipExactDuplicates != skipExactDuplicates) return false;
    const auto index = transfer->second.fileIndices.find(fileId);
    if (index == transfer->second.fileIndices.end()) return false;
    const auto& file = transfer->second.files[index->second];
    if (file.name != name || file.sizeBytes != sizeBytes) return false;
    transfer->second.lastActivity = m_now();
    return true;
}

void NativeSessionStore::markFileTerminal(
    const std::string& transferId, const std::string& token, const std::string& fileId, bool skipped,
    const std::string& savedName) {
    std::lock_guard lock(m_mutex);
    const auto tokenHash = sha256Hex(token);
    auto transfer = std::find_if(m_transfers.begin(), m_transfers.end(), [&](const auto& value) {
        return value.second.transferId == transferId &&
            constantTimeEqual(value.second.tokenHash, tokenHash);
    });
    if (transfer == m_transfers.end()) return;
    auto index = transfer->second.fileIndices.find(fileId);
    if (index != transfer->second.fileIndices.end()) {
        auto& file = transfer->second.files[index->second];
        if (!file.terminal) {
            if (transfer->second.paged) {
                lmt::sqlite::Transaction transaction(m_transferJournal);
                lmt::sqlite::Statement update(m_transferJournal,
                    "UPDATE windows_files SET outcome=?,saved_name=?"
                    " WHERE device_id=? AND transfer_id=? AND file_id=? AND outcome IS NULL;");
                update.text(1, skipped ? "skipped" : "received");
                update.text(2, savedName);
                update.text(3, transfer->second.deviceId);
                update.text(4, transferId);
                update.text(5, fileId);
                update.done();
                lmt::sqlite::Statement touch(m_transferJournal,
                    "UPDATE windows_transfers SET updated_at=unixepoch() WHERE device_id=? AND transfer_id=?;");
                touch.text(1, transfer->second.deviceId);
                touch.text(2, transferId);
                touch.done();
                transaction.commit();
            }
            file.terminal = true;
            file.skipped = skipped;
            file.savedName = savedName;
        }
    }
    // Keep a completed grant alive until the sender performs authenticated
    // cleanup. This preserves idempotent final-chunk retries when the response
    // is lost after the receiver has committed the file.
}

void NativeSessionStore::publishTransferResult(
    const std::string& transferId, const std::string& token, const std::string& outcome,
    const std::string& timing) {
    if (!m_pipeServer) return;
    std::lock_guard lock(m_mutex);
    const auto tokenHash = sha256Hex(token);
    const auto item = std::find_if(m_transfers.begin(), m_transfers.end(), [&](const auto& entry) {
        return entry.second.transferId == transferId &&
            constantTimeEqual(entry.second.tokenHash, tokenHash);
    });
    if (item == m_transfers.end() || item->second.resultPublished ||
        (item->second.state != TransferState::Approved &&
         item->second.state != TransferState::Cancelled)) return;

    const auto& transfer = item->second;
    if (transfer.paged) {
        lmt::sqlite::Statement finish(m_transferJournal,
            "UPDATE windows_transfers SET outcome=?,updated_at=unixepoch() WHERE device_id=? AND transfer_id=?;");
        finish.text(1, outcome);
        finish.text(2, transfer.deviceId);
        finish.text(3, transfer.transferId);
        finish.done();
    }
    json files = json::array();
    size_t saved = 0;
    size_t skipped = 0;
    unsigned long long savedBytes = 0;
    size_t offset = 0;
    for (const auto& file : transfer.files) {
        if (file.terminal && file.skipped) ++skipped;
        if (file.terminal && !file.skipped) { ++saved; savedBytes += file.sizeBytes; }
        auto displayName = file.savedName.empty() || file.skipped ? file.name : file.savedName;
        for (auto& ch : displayName) if (static_cast<unsigned char>(ch) < 32) ch = ' ';
        const auto status = !file.terminal ? "not_received" :
            file.skipped ? "skipped" : "received";
        files.push_back(json::array({std::move(displayName), status, file.sizeBytes}));
        if (transfer.paged && (files.size() == 256 || offset + files.size() == transfer.files.size())) {
            m_pipeServer->sendControlResponse("native_file_page", json{
                {"requestId", transfer.requestId}, {"offset", offset}, {"files", files}
            }.dump());
            offset += files.size();
            files.clear();
        }
    }
    json result{
        {"requestId", transfer.requestId}, {"deviceName", transfer.deviceName},
        {"outcome", outcome}, {"files", std::move(files)}
    };
    if (transfer.paged) result["totals"] = {{"received", saved}, {"skipped", skipped},
        {"notReceived", transfer.files.size() - saved - skipped}, {"savedBytes", savedBytes}};
    if (!timing.empty() && timing.size() <= 64 &&
        timing.find_first_not_of("0123456789,") == std::string::npos)
        result["timing"] = timing;
    m_pipeServer->sendNativeTransferResult(result.dump());
    item->second.resultPublished = true;
}

NativeSessionStore::Result NativeSessionStore::cancelTransfer(
    const std::string& transferId, const std::string& token) {
    std::lock_guard lock(m_mutex);
    auto item = std::find_if(m_transfers.begin(), m_transfers.end(), [&](const auto& value) {
        return value.second.transferId == transferId &&
            constantTimeEqual(value.second.tokenHash, sha256Hex(token));
    });
    if (item == m_transfers.end()) {
        return error(401, "transfer_grant_rejected", "The transfer grant was rejected.");
    }
    item->second.state = TransferState::Cancelled;
    logNativeDiagnostic(json{{"event", "transfer_cancelled"}});
    return {200, json{{"ok", true}}};
}

bool NativeSessionStore::revokeDevice(const std::string& deviceId) {
    std::lock_guard lock(m_mutex);
    if (!m_pairingStore->revoke(deviceId)) return false;
    revokeDeviceLocked(deviceId);
    return true;
}

void NativeSessionStore::revokeDeviceLocked(const std::string& deviceId) {
    for (auto item = m_pairings.begin(); item != m_pairings.end();) {
        if (item->second.deviceId == deviceId) item = m_pairings.erase(item);
        else ++item;
    }
    for (auto& item : m_transfers) {
        if (item.second.deviceId == deviceId) item.second.state = TransferState::Cancelled;
    }
    logNativeDiagnostic(json{{"event", "device_revoked"}});
}

void NativeSessionStore::revokeAll() {
    std::lock_guard lock(m_mutex);
    m_pairingStore->revokeAll();
    m_pairings.clear();
    m_transfers.clear();
    m_pairingWindowExpiresAt = {};
    logNativeDiagnostic(json{{"event", "all_devices_revoked"}});
}
