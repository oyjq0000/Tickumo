import SwiftUI

struct AlmanacView: View {
    @ObservedObject var model: ClockModel
    let palette: Palette
    private var date: Day { model.selected }
    private var today: Bool { date == model.today }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 6) {
                Button { model.screen = .calendar } label: {
                    Label("月历", systemImage: "chevron.left")
                }.buttonStyle(.borderless).help("返回月历 Esc")
                Spacer()
                turn(-1)
                Text("\(String(date.year))年\(date.label)").font(.system(size: 15, weight: .semibold)).monospacedDigit()
                turn(1)
                Spacer()
                Button("今天") { model.select(model.today) }.buttonStyle(.borderless)
                    .keyboardShortcut("t", modifiers: []).disabled(today)
            }.padding(.horizontal, 20).frame(height: 51)
            Divider()
            ScrollView {
                VStack(alignment: .leading, spacing: 13) {
                    if let a = model.almanac.details(date), let lunar = model.detail.lunar {
                        header(a,lunar)
                        VStack(alignment: .leading, spacing: 9) {
                            advice("宜", a.yi, palette.teal)
                            advice("忌", a.ji, palette.orange)
                        }.padding(.horizontal, 5)
                        Divider()
                        facts(a)
                        VStack(alignment: .leading, spacing: 5) {
                            Text("「\(a.verse)」").font(.system(size: 14, weight: .medium, design: .serif))
                                .foregroundStyle(palette.violet)
                            HStack {
                                Text("每日一言")
                                Spacer()
                                Text("—— " + a.author)
                            }.font(.system(size: 11)).foregroundStyle(palette.subtle).padding(.horizontal, 5)
                        }
                        .padding(.horizontal, 10).padding(.vertical, 11)
                        .background(palette.wash, in: RoundedRectangle(cornerRadius: 12))
                        Text("宜忌依十二建星推算，月相按农历日估算，仅供民俗参考。")
                            .font(.system(size: 10.5)).foregroundStyle(palette.subtle).padding(.horizontal, 3)
                    } else {
                        Label("黄历从 1901 年 2 月 19 日起提供", systemImage:"calendar")
                            .padding().foregroundStyle(palette.subtle)
                    }
                }.frame(maxWidth: .infinity, alignment: .leading)
                    .padding(.horizontal, 19).padding(.vertical, 13)
            }.id(date)
            Divider()
            progress
        }
    }

    private func turn(_ offset: Int) -> some View {
        let next = date.adding(days: offset)
        return Button { model.select(next) } label: {
            Image(systemName: offset < 0 ? "chevron.left" : "chevron.right")
                .frame(width: 24, height: 28).contentShape(Rectangle())
        }.buttonStyle(.plain).disabled(!Day.bounds.contains(next))
            .accessibilityLabel(offset < 0 ? "前一天" : "后一天")
    }

    private func header(_ a: AlmanacDetails, _ lunar: LunarDay) -> some View {
        let info = model.detail
        let mark = model.mark(for: info)
        let occasions = (info.festivals + [info.term].compactMap { $0 }).joined(separator: " · ")
        let pillars = [lunar.yearTitle, a.month + "月", a.day + "日",
                       today ? a.hourPillar(model.reading.main.minute / 60).map { $0 + "时" } : nil]
            .compactMap { $0 }.joined(separator: " · ")
        let holiday = model.holidayHint(date)
        return HStack(spacing: 8) {
            VStack(alignment: .leading, spacing: 7) {
                HStack(spacing: 6) {
                    Text(lunar.monthTitle + lunar.dayTitle).font(.system(size: 21, weight: .semibold, design: .serif))
                    if !occasions.isEmpty {
                        Text(occasions).font(.system(size: 12, weight: .semibold)).foregroundStyle(palette.violet)
                    }
                    if let mark {
                        Text(mark.kind.rawValue).font(.system(size: 11, weight: .bold))
                            .foregroundStyle(mark.kind == .rest ? palette.teal : palette.orange)
                    }
                }
                Text(pillars).font(.system(size: 12.5, weight: .medium)).lineLimit(1).minimumScaleFactor(0.85)
                let reason = mark?.reason ?? ""
                let repeated = reason.isEmpty || holiday?.contains(reason) == true || occasions.contains(reason)
                Text([repeated ? nil : reason,holiday].compactMap { $0 }.joined(separator: " · "))
                    .font(.system(size: 11.5)).foregroundStyle(palette.subtle)
            }
            Spacer(minLength: 0)
            VStack(spacing: 5) {
                MoonDisk(day: lunar.day).frame(width: 35, height: 35)
                Text(a.moon).font(.system(size: 10.5)).foregroundStyle(palette.subtle)
            }.frame(width: 62)
        }
        .padding(.leading, 15).padding(.trailing, 9).padding(.vertical, 13)
        .background(LinearGradient(colors: [palette.wash, palette.violet.opacity(0.14)],
                                   startPoint: .topLeading, endPoint: .bottomTrailing),
                    in: RoundedRectangle(cornerRadius: 15, style: .continuous))
    }

    private func advice(_ badge: String, _ text: String, _ color: Color) -> some View {
        HStack(spacing: 12) {
            Text(badge).font(.system(size: 14, weight: .semibold))
                .frame(width: 26, height: 26).foregroundStyle(color)
                .background(color.opacity(0.13), in: RoundedRectangle(cornerRadius: 7))
            Text(text.replacingOccurrences(of:" ",with:"   ")).font(.system(size: 14, weight: .medium))
        }
    }

    private func fact(_ key: String, _ value: String) -> some View {
        HStack(alignment: .firstTextBaseline, spacing: 8) {
            Text(key).font(.system(size: 12)).foregroundStyle(palette.subtle).frame(width: 50, alignment: .leading)
            Text(value).font(.system(size: 13, weight: .medium)).fixedSize(horizontal: false, vertical: true)
        }.accessibilityElement(children: .combine)
    }

    private func facts(_ a: AlmanacDetails) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            pair("建除", a.officer + "日", "值神", a.spirit + (a.yellow ? "（黄道）" : "（黑道）"))
            pair("纳音", a.nayin, "冲煞", a.clash)
            pair("喜神", a.joy, "财神", a.wealth)
            fact("彭祖百忌", a.taboo)
            fact("星宿", a.star + " · " + a.region)
            fact("物候", [a.term,a.hou,a.season].compactMap { $0 }.joined(separator: " · "))
        }.padding(.horizontal, 5)
    }

    private func pair(_ first: String, _ value: String, _ second: String, _ other: String) -> some View {
        HStack(spacing: 0) {
            fact(first,value).frame(width: 150, alignment: .leading)
            fact(second,other)
        }
    }

    private var progress: some View {
        let minute = model.reading.main.minute
        return VStack(spacing: 6) {
            HStack {
                Text("第\(date.isoWeek)周 · 第\(date.dayOfYear)天")
                Spacer()
                Text("年进度 \(date.yearPercent)%").foregroundStyle(palette.violet)
            }
            if today {
                HStack {
                    Text("今日已过 " + model.reading.main.time)
                    Spacer()
                    Text("剩余 " + Day.clock(1440 - minute))
                }
            }
            GeometryReader { size in
                Capsule().fill(palette.wash)
                Capsule().fill(palette.violet).frame(width: size.size.width * (today ?
                    CGFloat(minute) / 1440 : CGFloat(date.yearPercent) / 100))
            }.frame(height: 4)
        }.monospacedDigit().font(.system(size: 12)).foregroundStyle(palette.subtle)
            .padding(.horizontal, 22).padding(.vertical, 12)
    }
}

/// A schematic illuminated disk for the lunar day, independent of display theme.
private struct MoonDisk: View {
    let day: Int
    var body: some View {
        Canvas { context, size in
            let r = min(size.width,size.height) / 2
            let disk = Path(ellipseIn: CGRect(x: 0,y: 0,width: 2*r,height: 2*r))
            context.fill(disk, with: .color(Color(red:0.23,green:0.19,blue:0.38)))
            if day > 1 && day < 30 {
                let angle = 2 * CGFloat.pi * CGFloat(day - 1) / 29.5
                let direction: CGFloat = day > 16 ? -1 : 1
                var lit = Path()
                for i in 0...120 {
                    let theta = CGFloat(i <= 60 ? i : 120-i) * .pi / 60
                    let x = r + direction * r * sin(theta) * (i <= 60 ? 1 : cos(angle))
                    let point = CGPoint(x:x, y:r - r * cos(theta))
                    if i == 0 { lit.move(to:point) } else { lit.addLine(to:point) }
                }
                context.fill(lit, with:.color(Color(red:1,green:0.85,blue:0.54)))
            }
            context.stroke(disk,with:.color(.purple.opacity(0.3)),lineWidth:1)
        }.accessibilityHidden(true)
    }
}
