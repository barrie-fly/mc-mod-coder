namespace MCModCoder.Core.Models;

/// <summary>方块目录分组</summary>
public sealed record BlockCategory(string Name, IReadOnlyList<string> Blocks);

/// <summary>
/// 结构编辑器可选方块目录。只收录常用原版方块与少量模组示例；
/// 用户仍可在自定义框输入任意 <c>namespace:block_id</c>，不限制模组。
/// </summary>
public static class BlockCatalog
{
    private static readonly BlockCategory[] Groups =
    {
        new("建筑方块", new[]
        {
            "minecraft:stone", "minecraft:cobblestone", "minecraft:stone_bricks",
            "minecraft:mossy_stone_bricks", "minecraft:cracked_stone_bricks", "minecraft:chiseled_stone_bricks",
            "minecraft:smooth_stone", "minecraft:granite", "minecraft:polished_granite",
            "minecraft:diorite", "minecraft:polished_diorite", "minecraft:andesite", "minecraft:polished_andesite",
            "minecraft:deepslate", "minecraft:cobbled_deepslate", "minecraft:deepslate_bricks",
            "minecraft:deepslate_tiles", "minecraft:polished_deepslate",
            "minecraft:bricks", "minecraft:mud_bricks", "minecraft:sandstone", "minecraft:smooth_sandstone",
            "minecraft:cut_sandstone", "minecraft:red_sandstone", "minecraft:quartz_block",
            "minecraft:smooth_quartz", "minecraft:chiseled_quartz_block", "minecraft:prismarine",
            "minecraft:prismarine_bricks", "minecraft:dark_prismarine", "minecraft:calcite",
            "minecraft:tuff", "minecraft:polished_tuff", "minecraft:blackstone",
            "minecraft:polished_blackstone", "minecraft:polished_blackstone_bricks",
            "minecraft:basalt", "minecraft:smooth_basalt", "minecraft:nether_bricks",
            "minecraft:red_nether_bricks", "minecraft:end_stone", "minecraft:end_stone_bricks",
            "minecraft:purpur_block", "minecraft:copper_block", "minecraft:exposed_copper",
            "minecraft:weathered_copper", "minecraft:oxidized_copper", "minecraft:cut_copper",
            "minecraft:iron_block", "minecraft:gold_block", "minecraft:diamond_block",
            "minecraft:emerald_block", "minecraft:netherite_block", "minecraft:lapis_block",
            "minecraft:redstone_block", "minecraft:coal_block", "minecraft:amethyst_block"
        }),
        new("木材与植物", new[]
        {
            "minecraft:oak_planks", "minecraft:spruce_planks", "minecraft:birch_planks",
            "minecraft:jungle_planks", "minecraft:acacia_planks", "minecraft:dark_oak_planks",
            "minecraft:mangrove_planks", "minecraft:cherry_planks", "minecraft:bamboo_planks",
            "minecraft:crimson_planks", "minecraft:warped_planks",
            "minecraft:oak_log", "minecraft:spruce_log", "minecraft:birch_log", "minecraft:jungle_log",
            "minecraft:acacia_log", "minecraft:dark_oak_log", "minecraft:mangrove_log", "minecraft:cherry_log",
            "minecraft:stripped_oak_log", "minecraft:stripped_spruce_log", "minecraft:stripped_birch_log",
            "minecraft:oak_leaves", "minecraft:spruce_leaves", "minecraft:birch_leaves",
            "minecraft:jungle_leaves", "minecraft:acacia_leaves", "minecraft:dark_oak_leaves",
            "minecraft:azalea_leaves", "minecraft:flowering_azalea_leaves",
            "minecraft:moss_block", "minecraft:moss_carpet", "minecraft:cave_vines",
            "minecraft:glow_lichen", "minecraft:sculk", "minecraft:sculk_catalyst",
            "minecraft:mushroom_stem", "minecraft:brown_mushroom_block", "minecraft:red_mushroom_block"
        }),
        new("自然地形", new[]
        {
            "minecraft:dirt", "minecraft:coarse_dirt", "minecraft:rooted_dirt", "minecraft:grass_block",
            "minecraft:podzol", "minecraft:mycelium", "minecraft:farmland", "minecraft:mud",
            "minecraft:clay", "minecraft:gravel", "minecraft:sand", "minecraft:red_sand",
            "minecraft:snow_block", "minecraft:ice", "minecraft:packed_ice", "minecraft:blue_ice",
            "minecraft:water", "minecraft:lava", "minecraft:netherrack", "minecraft:soul_sand",
            "minecraft:soul_soil", "minecraft:magma_block", "minecraft:obsidian",
            "minecraft:crying_obsidian", "minecraft:bedrock", "minecraft:sponge", "minecraft:wet_sponge",
            "minecraft:hay_block", "minecraft:dried_kelp_block", "minecraft:bone_block"
        }),
        new("功能方块", new[]
        {
            "minecraft:crafting_table", "minecraft:furnace", "minecraft:blast_furnace",
            "minecraft:smoker", "minecraft:chest", "minecraft:trapped_chest", "minecraft:barrel",
            "minecraft:hopper", "minecraft:dropper", "minecraft:dispenser", "minecraft:observer",
            "minecraft:piston", "minecraft:sticky_piston", "minecraft:redstone_lamp",
            "minecraft:repeater", "minecraft:comparator", "minecraft:redstone_torch",
            "minecraft:lever", "minecraft:stone_button", "minecraft:stone_pressure_plate",
            "minecraft:tripwire_hook", "minecraft:target", "minecraft:note_block",
            "minecraft:jukebox", "minecraft:bookshelf", "minecraft:chiseled_bookshelf",
            "minecraft:lectern", "minecraft:enchanting_table", "minecraft:anvil",
            "minecraft:chipped_anvil", "minecraft:damaged_anvil", "minecraft:smithing_table",
            "minecraft:grindstone", "minecraft:stonecutter", "minecraft:loom",
            "minecraft:cartography_table", "minecraft:fletching_table", "minecraft:brewing_stand",
            "minecraft:cauldron", "minecraft:beacon", "minecraft:conduit", "minecraft:spawner",
            "minecraft:end_portal_frame", "minecraft:lodestone", "minecraft:respawn_anchor",
            "minecraft:bell", "minecraft:campfire", "minecraft:soul_campfire",
            "minecraft:ladder", "minecraft:scaffolding", "minecraft:rail",
            "minecraft:powered_rail", "minecraft:detector_rail", "minecraft:activator_rail",
            "minecraft:chain", "minecraft:iron_bars", "minecraft:glass", "minecraft:glass_pane",
            "minecraft:tinted_glass", "minecraft:slime_block", "minecraft:honey_block"
        }),
        new("装饰与颜色", new[]
        {
            "minecraft:white_wool", "minecraft:light_gray_wool", "minecraft:gray_wool", "minecraft:black_wool",
            "minecraft:brown_wool", "minecraft:red_wool", "minecraft:orange_wool", "minecraft:yellow_wool",
            "minecraft:lime_wool", "minecraft:green_wool", "minecraft:cyan_wool", "minecraft:light_blue_wool",
            "minecraft:blue_wool", "minecraft:purple_wool", "minecraft:magenta_wool", "minecraft:pink_wool",
            "minecraft:white_concrete", "minecraft:light_gray_concrete", "minecraft:gray_concrete",
            "minecraft:black_concrete", "minecraft:brown_concrete", "minecraft:red_concrete",
            "minecraft:orange_concrete", "minecraft:yellow_concrete", "minecraft:lime_concrete",
            "minecraft:green_concrete", "minecraft:cyan_concrete", "minecraft:light_blue_concrete",
            "minecraft:blue_concrete", "minecraft:purple_concrete", "minecraft:magenta_concrete",
            "minecraft:pink_concrete",
            "minecraft:terracotta", "minecraft:white_terracotta", "minecraft:black_terracotta",
            "minecraft:red_terracotta", "minecraft:blue_terracotta",
            "minecraft:white_stained_glass", "minecraft:black_stained_glass", "minecraft:red_stained_glass",
            "minecraft:blue_stained_glass", "minecraft:green_stained_glass", "minecraft:yellow_stained_glass",
            "minecraft:white_carpet", "minecraft:black_carpet", "minecraft:red_carpet", "minecraft:blue_carpet",
            "minecraft:lantern", "minecraft:soul_lantern", "minecraft:torch", "minecraft:soul_torch",
            "minecraft:candle", "minecraft:white_candle", "minecraft:red_candle", "minecraft:blue_candle",
            "minecraft:flower_pot", "minecraft:painting", "minecraft:item_frame",
            "minecraft:glow_item_frame", "minecraft:armor_stand", "minecraft:white_bed"
        }),
        new("模组方块示例", new[]
        {
            "create:cogwheel", "create:large_cogwheel", "create:shaft", "create:andesite_casing",
            "create:brass_casing", "create:copper_casing", "create:mechanical_press",
            "create:millstone", "create:crushing_wheel", "create:fluid_tank", "create:basin",
            "mekanism:steel_block", "mekanism:enriched_iron_block", "mekanism:osmium_block",
            "thermal:machine_frame", "immersiveengineering:steel_block",
            "botania:livingwood", "botania:livingrock", "botania:mana_block",
            "thaumcraft:arcane_stone", "thaumcraft:infusion_altar",
            "ars_nouveau:arcane_core", "ars_nouveau:source_jar", "bloodmagic:blood_altar"
        }),
    };

    public static IReadOnlyList<BlockCategory> Categories => Groups;

    /// <summary>去重后的全部方块 ID（保持分组顺序）</summary>
    public static IReadOnlyList<string> All { get; } = Groups
        .SelectMany(g => g.Blocks)
        .Distinct(StringComparer.Ordinal)
        .ToList();

    /// <summary>新结构的默认调色板（不含 air，air 由索引 0 固定占位）</summary>
    public static IReadOnlyList<string> DefaultPalette { get; } = new[]
    {
        "minecraft:stone", "minecraft:cobblestone", "minecraft:stone_bricks", "minecraft:deepslate_bricks",
        "minecraft:oak_planks", "minecraft:spruce_planks", "minecraft:oak_log", "minecraft:stripped_oak_log",
        "minecraft:glass", "minecraft:iron_block", "minecraft:gold_block", "minecraft:diamond_block",
        "minecraft:glowstone", "minecraft:sea_lantern", "minecraft:bricks", "minecraft:quartz_block",
        "minecraft:white_concrete", "minecraft:black_concrete", "minecraft:red_concrete",
        "minecraft:water", "minecraft:lava", "minecraft:grass_block", "minecraft:dirt", "minecraft:sand"
    };
}
