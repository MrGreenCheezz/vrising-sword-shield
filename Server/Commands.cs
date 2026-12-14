using System;
using ProjectM;
using Unity.Entities;
using VampireCommandFramework;

namespace SwordShield;

/// <summary>
/// .ss give [which] (admin): one of our weapons into your bag (3 .. 8 the tier, a6 / a8 ancestral, u the unique one).
/// .ss info: what the weapons do.
/// Replies are short and few: a formatted chat line freezes his game for a moment (memory: chat line cost).
/// </summary>
[CommandGroup(name: "swordshield", "ss")]
internal static class Commands
{
    [Command(name: "give", shortHand: "g", usage: ".ss give [3..8|a6|a8|u|ax1..ax8|axa6|axa8|axu8]", description: "Положить оружие мода себе в сумку. «Меч и щит»: 3–8 — тир (по умолчанию 3, медный), a6 / a8 — фамильный, u — легендарный. Метательные топоры: ax3–ax8 (только админ).", adminOnly: true)]
    public static void Give(ChatCommandContext ctx, string which = "3")
    {
        Catalog.Weapon weapon = Catalog.WeaponByKey(which);
        if (weapon == null) { ctx.Reply("«Меч и щит»: есть 3, 4, 5, 6, 7, 8 (тиры), a6 и a8 (фамильные), u (легендарный); метательные топоры: ax1 … ax8, axa6, axa8 (фамильные), axu8 (легендарные)."); return; }
        Copy item = Catalog.ItemOf(weapon);
        if (!Server.Ready || item == null || !item.Ok) { ctx.Reply($"«{weapon.Name}»: оружие не создано, смотри лог сервера."); return; }
        Entity character = ctx.Event.SenderCharacterEntity;
        if (!Tools.TryInventory(character, out Entity inventory)) { ctx.Reply("«Меч и щит»: не нашёл твою сумку."); return; }
        try
        {
            AddItemResponse added = Server.Manager.TryAddInventoryItem(inventory, item.Guid, 1);
            bool ok = added.Result == AddItemResult.Success_Complete || added.Result == AddItemResult.Success_Equipped;
            ctx.Reply(ok ? $"«{weapon.Name}» в сумке." : $"«{weapon.Name}»: не положил ({added.Result}); освободи место в сумке.");
        }
        catch (Exception ex)
        {
            Game.Log.LogError($"{ModInfo.NAME}: giving the weapon failed: {ex}");
            ctx.Reply("«Меч и щит»: ошибка, смотри лог сервера.");
        }
    }

    [Command(name: "flash", shortHand: "f", usage: ".ss flash [N | set N | set 0]", description: "Эффект при поимке метательного топора: без числа — список, N — показать на себе, set N — оставить этот, set 0 — вернуть тот, что в файле оружия.", adminOnly: true)]
    public static void Flash(ChatCommandContext ctx, string what = "", int number = -1)
    {
        var all = Returns.Choices;
        if (what == "")
        {
            // one reply for the whole list (every chat line costs him a moment)
            var text = new System.Text.StringBuilder("Эффекты поимки (.ss flash N — показать, .ss flash set N — оставить):");
            for (int i = 0; i < all.Length; i++) text.Append($"\n{i + 1} — {all[i].Name}{(Returns.Chosen == all[i].Guid ? " (выбран)" : "")}");
            ctx.Reply(text.ToString());
            return;
        }
        bool keep = what == "set";
        int n = keep ? number : (int.TryParse(what, out int parsed) ? parsed : -1);
        if (keep && n == 0) { ctx.Reply(Returns.SaveChoice(0) ? "Эффект поимки: снова тот, что в файле оружия." : "Не записал выбор, смотри лог сервера."); return; }
        if (n < 1 || n > all.Length) { ctx.Reply($"Эффект поимки: число от 1 до {all.Length} (.ss flash — список)."); return; }
        bool shown = Returns.Show(ctx.Event.SenderCharacterEntity, all[n - 1].Guid);
        if (keep) ctx.Reply(Returns.SaveChoice(all[n - 1].Guid) ? $"Эффект поимки: {n} — {all[n - 1].Name}." : "Не записал выбор, смотри лог сервера.");
        else if (!shown) ctx.Reply("Эффект не создан, смотри лог сервера.");
    }

    [Command(name: "info", shortHand: "i", usage: ".ss info", description: "Что умеет «Меч и щит».")]
    public static void Info(ChatCommandContext ctx)
    {
        ctx.Reply($"«Меч и щит»: ЛКМ — три удара (A-B-C); Q — парирование: {Catalog.ParryWindow:0.0} с блока спереди, оглушает бьющего вблизи, перезарядка {Catalog.ParryCooldown:0} с; "
            + $"E (с железного) — удар щитом и барьер на {Catalog.BarrierSeconds:0} с ({Catalog.BarrierOfMaxHealth * 100:0}% макс. здоровья), перезарядка {Catalog.BashCooldown:0} с.");
    }
}
