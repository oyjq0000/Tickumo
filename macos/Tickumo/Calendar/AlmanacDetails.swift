import Foundation

/// Require the full set of build-time Windows tables before indexing any of them.
struct AlmanacTables {
    let nayin, officers, yi, ji, spirits, sha, joy, wealth, stemTaboo, branchTaboo: [String]
    let winter, seasons, stars, animals, regions, verses: [String]

    init(resources: URL) throws {
        let data = try Data(contentsOf: resources.appendingPathComponent("almanac.json"))
        let rows = try JSONDecoder().decode([String:[String]].self, from: data)
        func table(_ name: String, _ count: Int) throws -> [String] {
            guard let values = rows[name], values.count == count, !values.contains("") else {
                throw CocoaError(.fileReadCorruptFile)
            }
            return values
        }
        nayin = try table("NayinTable", 30)
        officers = try table("Officers", 12)
        yi = try table("OfficerYi", 12)
        ji = try table("OfficerJi", 12)
        spirits = try table("ZhiShenNames", 12)
        sha = try table("ShaDir", 4)
        joy = try table("XiShenDir", 5)
        wealth = try table("CaiShenDir", 5)
        stemTaboo = try table("PengZuStems", 10)
        branchTaboo = try table("PengZuBranches", 12)
        winter = try table("JiuNames", 9)
        seasons = try table("HouTable", 72)
        stars = try table("XiuNames", 28)
        animals = try table("XiuAnimals", 28)
        regions = try table("XiuRegions", 4)
        guard let quotes = rows["Quotes"], !quotes.isEmpty,
              quotes.allSatisfy({ $0.split(separator:"|").count == 2 }) else {
            throw CocoaError(.fileReadCorruptFile)
        }
        verses = quotes
    }
}

extension Day {
    var dayOfYear: Int { Day(year, 1, 1).days(to: self) + 1 }
    var isoWeek: Int { (adding(days: 3 - (weekday + 6) % 7).dayOfYear - 1) / 7 + 1 }
    var yearPercent: Int {
        Int((Double(dayOfYear * 100) / Double(Day(year, 12, 31).dayOfYear)).rounded(.toNearestOrEven))
    }
    fileprivate var cycle: Int { positiveMod(Day(1949, 10, 1).days(to: self), 60) }
}

private func positiveMod(_ n: Int, _ m: Int) -> Int { (n % m + m) % m }

struct AlmanacDetails {
    let month, day, officer, yi, ji, clash, nayin, spirit, joy, wealth, taboo: String
    let yellow: Bool
    let star, region, term, hou, moon, verse, author: String
    let season: String?
    private let stem: Int

    private static func pillar(_ stem: Int, _ branch: Int) -> String {
        "\(LunarDay.stems[stem % 10])\(LunarDay.branches[branch % 12])"
    }

    func hourPillar(_ hour: Int) -> String? {
        guard (0...23).contains(hour) else { return nil }
        let branch = (hour + 1) / 2 % 12
        return Self.pillar(stem % 5 * 2 + branch, branch)
    }

    fileprivate init(date: Day, lunar: LunarDay, terms: [Day], winter: Day, tables t: AlmanacTables) {
        // Year and zodiac follow Chinese New Year. Month boundaries use the twelve
        // jie, and only the first month stem uses Start of Spring as the year boundary.
        let year = date < terms[2] ? date.year - 1 : date.year
        let termIndex = terms.lastIndex(where: { $0 <= date }) ?? -1
        let index = termIndex < 0 ? 23 : termIndex
        let monthIndex = (index / 2 + 11) % 12
        let monthBranch = (2 + monthIndex) % 12
        month = Self.pillar((year - 4) % 5 * 2 + 2 + monthIndex, monthBranch)
        let cycle = date.cycle, branch = cycle % 12
        stem = cycle % 10
        day = Self.pillar(cycle, cycle)
        let officerIndex = positiveMod(branch - monthBranch, 12)
        officer = t.officers[officerIndex]
        yi = t.yi[officerIndex]
        ji = t.ji[officerIndex]
        nayin = t.nayin[cycle / 2]
        let opposite = (cycle + 30) % 60
        clash = "冲\(LunarDay.animals[opposite % 12])（\(Self.pillar(opposite, opposite))）· 煞\(t.sha[branch % 4])"
        let spiritIndex = positiveMod(branch - (8 + monthBranch * 2), 12)
        spirit = t.spirits[spiritIndex]
        yellow = [0,1,4,5,7,10].contains(spiritIndex)
        joy = t.joy[stem % 5]
        wealth = t.wealth[stem / 2]
        taboo = t.stemTaboo[stem] + " · " + t.branchTaboo[branch]

        let xiu = positiveMod(Day(1986, 5, 29).days(to: date) + 7, 28)
        star = t.stars[xiu] + t.animals[xiu]
        region = t.regions[xiu / 7]
        let since = (termIndex < 0 ? winter : terms[index]).days(to: date)
        term = Almanac.termNames[index]
        hou = t.seasons[index * 3 + min(2, since / 5)]
        switch lunar.day {
        case 1: moon = "新月（朔）"
        case 2...6: moon = "娥眉月"
        case 7...8: moon = "上弦月"
        case 9...14: moon = "盈凸月"
        case 15...16: moon = "满月（望）"
        case 17...21: moon = "亏凸月"
        case 22...23: moon = "下弦月"
        case 30: moon = "晦月"
        default: moon = "残月"
        }
        let offset = winter.days(to: date)
        if (0..<81).contains(offset) {
            season = "\(t.winter[offset / 9]) 第\(offset % 9 + 1)天"
        } else if (7...8).contains(date.month) {
            // Count the first 庚 day inclusively, as on Windows.
            let first = terms[11].adding(days: 20 + positiveMod(6 - terms[11].cycle, 10))
            let last = terms[14].adding(days: positiveMod(6 - terms[14].cycle, 10))
            let n = first.days(to: date), end = last.days(to: date)
            if (0..<10).contains(n) { season = "初伏 第\(n + 1)天" }
            else if n >= 10 && end < 0 { season = "中伏 第\(n - 9)天" }
            else if (0..<10).contains(end) { season = "末伏 第\(end + 1)天" }
            else { season = nil }
        } else { season = nil }
        let quote = t.verses[(date.dayOfYear - 1 + date.year) % t.verses.count].split(separator: "|")
        verse = String(quote[0])
        author = String(quote[1])
    }
}

extension Almanac {
    func details(_ date: Day) -> AlmanacDetails? {
        guard let lunar = lunar(date), let dates = termDates[date.year] else { return nil }
        // The Windows term fallback for the December immediately before our data starts.
        let winter = date >= dates[23] ? dates[23] : termDates[date.year - 1]?[23] ?? Day(1900,12,21)
        return AlmanacDetails(date: date, lunar: lunar, terms: dates, winter: winter, tables: tables)
    }

    func monthYear(_ date: Day, compact: Bool = false) -> String {
        if let spring = solarDate(lunarYear: date.year, month: 1, day: 1),
           spring.month == date.month, spring.day > 1, let title = lunar(spring)?.yearTitle {
            return "\(spring.month)月\(spring.day)日起为" + (compact ? String(title.suffix(2)) : title)
        }
        return lunar(date.first)?.yearTitle ?? ""
    }

    func nextTerm(after date: Day) -> (String, Day)? {
        for year in date.year...date.year + 1 {
            if let next = termDates[year]?.first(where: { $0 > date }), let name = terms[next] {
                return (name, next)
            }
        }
        return nil
    }
}
