using MCModCoder.Core.Models;
using MCModCoder.Core.Serialization;
using MCModCoder.Core.Validation;

namespace MCModCoder.Core.Tests;

public class RecipeTests
{
    private static RecipeDefinition ShapedPickaxe() => new()
    {
        Id = "rubymod:ruby_pickaxe",
        Type = RecipeType.CraftingShaped,
        Pattern = new() { "XX ", " # ", " # " },
        Key = new()
        {
            ["X"] = IngredientSpec.Parse("minecraft:iron_ingot"),
            ["#"] = IngredientSpec.Parse("minecraft:stick"),
        },
        Result = new() { Item = "rubymod:ruby_pickaxe" },
    };

    [Fact]
    public void ShapedRecipe_JsonRoundtrip_PreservesPatternKeyAndResult()
    {
        var original = ShapedPickaxe();

        var json = RecipeJsonSerializer.ToDatapackJson(original);
        var back = RecipeJsonSerializer.FromJson(original.Id, json);

        Assert.NotNull(back);
        Assert.Equal(RecipeType.CraftingShaped, back!.Type);
        Assert.Equal(original.Pattern, back.Pattern);
        Assert.Equal("minecraft:iron_ingot", back.Key["X"].Item);
        Assert.Equal("minecraft:stick", back.Key["#"].Item);
        Assert.Equal("rubymod:ruby_pickaxe", back.Result.Item);
        Assert.Contains("minecraft:crafting_shaped", json);
    }

    [Fact]
    public void ShapelessRecipe_JsonRoundtrip_PreservesIngredients()
    {
        var original = new RecipeDefinition
        {
            Id = "rubymod:torch_bundle",
            Type = RecipeType.CraftingShapeless,
            ShapelessIngredients =
            {
                IngredientSpec.Parse("minecraft:stick"),
                IngredientSpec.Parse("#minecraft:coals"),
            },
            Result = new() { Item = "minecraft:torch", Count = 4 },
        };

        var back = RecipeJsonSerializer.FromJson(original.Id, RecipeJsonSerializer.ToDatapackJson(original));

        Assert.NotNull(back);
        Assert.Equal(RecipeType.CraftingShapeless, back!.Type);
        Assert.Equal(2, back.ShapelessIngredients.Count);
        Assert.Equal("#minecraft:coals", back.ShapelessIngredients[1].Tag);
        Assert.Equal(4, back.Result.Count);
    }

    [Fact]
    public void SmeltingRecipe_JsonRoundtrip_PreservesCookingTimeAndExperience()
    {
        var original = new RecipeDefinition
        {
            Id = "rubymod:ruby_smelt",
            Type = RecipeType.Smelting,
            Ingredient = IngredientSpec.Parse("rubymod:ruby_ore"),
            Result = new() { Item = "rubymod:ruby" },
            CookingTime = 160,
            Experience = 0.7,
        };

        var back = RecipeJsonSerializer.FromJson(original.Id, RecipeJsonSerializer.ToDatapackJson(original));

        Assert.NotNull(back);
        Assert.Equal("rubymod:ruby_ore", back!.Ingredient.Item);
        Assert.Equal(160, back.CookingTime);
        Assert.Equal(0.7, back.Experience, 3);
    }

    [Fact]
    public void StonecuttingRecipe_Export_KeepsCountAndResult()
    {
        var r = new RecipeDefinition
        {
            Id = "rubymod:ruby_slab",
            Type = RecipeType.Stonecutting,
            Ingredient = IngredientSpec.Parse("rubymod:ruby_block"),
            Result = new() { Item = "rubymod:ruby_slab", Count = 2 },
        };

        var back = RecipeJsonSerializer.FromJson(r.Id, RecipeJsonSerializer.ToDatapackJson(r));

        Assert.NotNull(back);
        Assert.Equal("rubymod:ruby_slab", back!.Result.Item);
        Assert.Equal(2, back.Result.Count);
        Assert.Equal("rubymod:ruby_block", back.Ingredient.Item);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("[1,2,3]")]
    public void FromJson_InvalidInput_ReturnsNull(string json)
    {
        Assert.Null(RecipeJsonSerializer.FromJson("x:y", json));
    }

    [Fact]
    public void Validator_FlagsEmptyIdAndResult()
    {
        var issues = RecipeValidator.Validate(new RecipeDefinition { Id = "", Result = new() { Item = "" } });

        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("ID"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("产物"));
    }

    [Fact]
    public void Validator_AcceptsValidShapelessRecipe()
    {
        var r = new RecipeDefinition
        {
            Id = "rubymod:torch",
            Type = RecipeType.CraftingShapeless,
            ShapelessIngredients = { IngredientSpec.Parse("minecraft:stick") },
            Result = new() { Item = "minecraft:torch" },
        };

        Assert.DoesNotContain(RecipeValidator.Validate(r), i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Validator_FlagsUndefinedPatternCharAndMixedRowLengths()
    {
        var r = new RecipeDefinition
        {
            Id = "rubymod:bad",
            Type = RecipeType.CraftingShaped,
            Pattern = new() { "XX", " # ", "YYY" },
            Key = new() { ["X"] = IngredientSpec.Parse("minecraft:iron_ingot") },
            Result = new() { Item = "minecraft:stone" },
        };

        var issues = RecipeValidator.Validate(r);

        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("'#'"));
        Assert.Contains(issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("长度"));
    }

    [Fact]
    public void ExportToDatapack_StripsTraversalAndDeduplicates()
    {
        var root = TestSupport.CreateTempDir();
        try
        {
            var recipes = new[]
            {
                new RecipeDefinition
                {
                    Id = "rubymod:../../evil",
                    Type = RecipeType.CraftingShapeless,
                    ShapelessIngredients = { IngredientSpec.Parse("minecraft:stick") },
                    Result = new() { Item = "minecraft:torch" },
                },
                new RecipeDefinition
                {
                    Id = "rubymod:evil",
                    Type = RecipeType.CraftingShapeless,
                    ShapelessIngredients = { IngredientSpec.Parse("minecraft:stick") },
                    Result = new() { Item = "minecraft:torch" },
                },
            };

            var written = RecipeJsonSerializer.ExportToDatapack(recipes, root, "rubymod");

            // 默认 pack_format=15（1.20.x）→ 目录名仍为 recipes；1.21+（≥48）为 recipe
            var recipeDir = Path.GetFullPath(Path.Combine(root, "data", "rubymod", "recipes"));
            var jsonFiles = written.Where(f => f.EndsWith(".json") && f != Path.Combine(root, "pack.mcmeta")).ToList();
            Assert.Equal(2, jsonFiles.Count);
            Assert.All(jsonFiles, f => Assert.StartsWith(recipeDir + Path.DirectorySeparatorChar, Path.GetFullPath(f)));
            Assert.True(File.Exists(Path.Combine(recipeDir, "evil.json")));
            Assert.True(File.Exists(Path.Combine(recipeDir, "evil_2.json")));
            Assert.True(File.Exists(Path.Combine(root, "pack.mcmeta")));
        }
        finally
        {
            TestSupport.DeleteTempDir(root);
        }
    }
}
