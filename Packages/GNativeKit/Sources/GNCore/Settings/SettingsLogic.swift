import Foundation

/// Hex colours as the custom Thread colour editor takes them.
public enum HexColor {
    /// `#RRGGBB` in upper case from `RRGGBB`, `#RRGGBB`, `RGB` or `#RGB`; `nil` for anything else.
    public static func normalize(_ text: String) -> String? {
        var digits = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if digits.hasPrefix("#") { digits.removeFirst() }
        guard digits.allSatisfy(\.isHexDigit), digits.allSatisfy(\.isASCII) else { return nil }
        if digits.count == 3 { digits = digits.map { "\($0)\($0)" }.joined() }
        guard digits.count == 6 else { return nil }
        return "#" + digits.uppercased()
    }

    public static func isValid(_ text: String) -> Bool { normalize(text) != nil }

    /// The colour of a hue (degrees, 0 to 360) on the picker's strip: fixed saturation and brightness so the strip reads as one family.
    public static func fromHue(_ degrees: Double, saturation: Double = 0.62, brightness: Double = 0.86) -> String {
        let hue = (degrees.truncatingRemainder(dividingBy: 360) + 360).truncatingRemainder(dividingBy: 360) / 60
        let chroma = brightness * saturation
        let x = chroma * (1 - abs(hue.truncatingRemainder(dividingBy: 2) - 1))
        let base: (Double, Double, Double) = switch Int(hue) {
        case 0: (chroma, x, 0)
        case 1: (x, chroma, 0)
        case 2: (0, chroma, x)
        case 3: (0, x, chroma)
        case 4: (x, 0, chroma)
        default: (chroma, 0, x)
        }
        let shift = brightness - chroma
        func byte(_ value: Double) -> Int { Int(((value + shift) * 255).rounded()) }
        return String(format: "#%02X%02X%02X", byte(base.0), byte(base.1), byte(base.2))
    }

    /// The hue of a hex colour in degrees (0 to 360), for placing the picker's handle.
    public static func hue(of hex: String) -> Double? {
        guard let normal = normalize(hex), let value = UInt32(normal.dropFirst(), radix: 16) else { return nil }
        let red = Double((value >> 16) & 0xFF) / 255
        let green = Double((value >> 8) & 0xFF) / 255
        let blue = Double(value & 0xFF) / 255
        let high = max(red, green, blue)
        let delta = high - min(red, green, blue)
        guard delta > 0 else { return 0 }
        let sector: Double = switch high {
        case red: ((green - blue) / delta).truncatingRemainder(dividingBy: 6)
        case green: (blue - red) / delta + 2
        default: (red - green) / delta + 4
        }
        let degrees = sector * 60
        return degrees < 0 ? degrees + 360 : degrees
    }
}

/// Sizes as Settings prints them ("0.9 GB", "340 MB"): decimal units, one decimal for GB.
public enum ByteText {
    public static func short(_ bytes: Int64) -> String {
        let value = Double(max(bytes, 0))
        if value >= 1_000_000_000 { return String(format: "%.1f GB", value / 1_000_000_000) }
        if value >= 1_000_000 { return String(format: "%.0f MB", value / 1_000_000) }
        if value >= 1_000 { return String(format: "%.0f KB", value / 1_000) }
        return "\(Int(value)) B"
    }

    /// Each part's share of the total, in 0...1; all zero gives all zero.
    public static func shares(_ parts: [Int64]) -> [Double] {
        let total = parts.reduce(0, +)
        guard total > 0 else { return parts.map { _ in 0 } }
        return parts.map { Double($0) / Double(total) }
    }
}
