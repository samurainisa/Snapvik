import Foundation
import Security
import CryptoKit

// The private signing key lives in the maintainer's login keychain. Never send it to a build runner.
let tag = Data("com.samurainisa.Snapvik.ReleaseSigning.v1".utf8)
let publicURL = URL(fileURLWithPath: "Resources/UpdatePublicKey.txt")

func stop(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(1)
}

func signingKey(allowCreation: Bool) -> SecKey {
    let query: [String: Any] = [
        kSecClass as String: kSecClassKey,
        kSecAttrKeyClass as String: kSecAttrKeyClassPrivate,
        kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
        kSecAttrApplicationTag as String: tag,
        kSecMatchLimit as String: kSecMatchLimitOne,
        kSecReturnRef as String: true
    ]
    var item: CFTypeRef?
    let status = SecItemCopyMatching(query as CFDictionary, &item)
    if status == errSecSuccess, let item { return item as! SecKey }
    guard status == errSecItemNotFound && allowCreation && !FileManager.default.fileExists(atPath: publicURL.path)
    else { stop("Ключ выпуска Snapvik не найден или недоступен в Связке ключей (\(status)). Ключ не заменён.") }
    let attributes: [String: Any] = [
        kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
        kSecAttrKeySizeInBits as String: 256,
        kSecPrivateKeyAttrs as String: [
            kSecAttrIsPermanent as String: true,
            kSecAttrApplicationTag as String: tag,
            kSecAttrLabel as String: "Snapvik · Release signing v1"
        ] as [String: Any]
    ]
    var error: Unmanaged<CFError>?
    guard let key = SecKeyCreateRandomKey(attributes as CFDictionary, &error)
    else { stop("Не удалось создать ключ выпуска. \(String(describing: error?.takeRetainedValue()))") }
    return key
}

func publicKey(_ secret: SecKey) throws -> P256.Signing.PublicKey {
    guard let key = SecKeyCopyPublicKey(secret), let data = SecKeyCopyExternalRepresentation(key, nil)
    else { stop("Не удалось получить открытый ключ.") }
    return try P256.Signing.PublicKey(x963Representation: data as Data)
}

func run() throws {
    let args = CommandLine.arguments
    guard args.count == 2, ["initialize", "check", "sign", "verify"].contains(args[1]) else {
        stop("ReleaseSigner initialize | check | sign | verify")
    }
    if args[1] == "verify" {
        let publicText = try String(contentsOf: publicURL, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines)
        let json = FileHandle.standardInput.readDataToEndOfFile()
        guard let der = Data(base64Encoded: publicText), json.count <= 131072,
              let envelope = try JSONSerialization.jsonObject(with: json) as? [String: String],
              let payload = Data(base64Encoded: envelope["payload"] ?? ""), !payload.isEmpty,
              let signature = Data(base64Encoded: envelope["signature"] ?? ""),
              try P256.Signing.PublicKey(derRepresentation: der).isValidSignature(
                P256.Signing.ECDSASignature(derRepresentation: signature), for: payload)
        else { stop("Подпись манифеста недействительна.") }
        return
    }
    let secret = signingKey(allowCreation: args[1] == "initialize")
    let key = try publicKey(secret)
    let encoded = key.derRepresentation.base64EncodedString()
    if args[1] == "initialize" && !FileManager.default.fileExists(atPath: publicURL.path) {
        try Data((encoded + "\n").utf8).write(to: publicURL, options: .withoutOverwriting)
    }
    let trusted = try String(contentsOf: publicURL, encoding: .utf8).trimmingCharacters(in: .whitespacesAndNewlines)
    guard trusted == encoded else { stop("Ключ выпуска не соответствует ключу, встроенному в приложение.") }
    if args[1] != "sign" { print("Snapvik release key OK"); return }
    let payload = FileHandle.standardInput.readDataToEndOfFile()
    guard payload.count < 90_000, let object = try JSONSerialization.jsonObject(with: payload) as? [String: Any],
          object["schema"] as? Int == 1, object["version"] is String, object["notes"] is String,
          let assets = object["assets"] as? [String: Any],
          Set(assets.keys) == Set(["macos-arm64", "windows-x64", "windows-x86"])
    else { stop("Некорректный манифест выпуска.") }
    var error: Unmanaged<CFError>?
    guard let data = SecKeyCreateSignature(secret, .ecdsaSignatureMessageX962SHA256, payload as CFData, &error)
    else { stop("Не удалось подписать манифест. \(String(describing: error?.takeRetainedValue()))") }
    let signature = try P256.Signing.ECDSASignature(derRepresentation: data as Data)
    guard key.isValidSignature(signature, for: payload) else { stop("Проверка подписи не пройдена.") }
    let envelope = ["payload": payload.base64EncodedString(), "signature": signature.derRepresentation.base64EncodedString()]
    let json = try JSONSerialization.data(withJSONObject: envelope, options: [.sortedKeys, .withoutEscapingSlashes])
    FileHandle.standardOutput.write(json)
}

do { try run() } catch { stop(error.localizedDescription) }
