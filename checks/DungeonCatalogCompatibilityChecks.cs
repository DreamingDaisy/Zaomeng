using System.Text.Json;
using DreamAssistant.Core;

internal static class DungeonCatalogCompatibilityChecks
{
    public static void Run(Catalog catalog,Action<string,Action> check,string root)
    {
        void Require(bool ok) { if(!ok)throw new InvalidDataException("Catalog compatibility failed"); }
        var groups=new uint[][] { [371902876,371902881],[371902877,371962822],[371902878,371992378],[371902879,371992455],[371902880,372022041] };
        TaskInstance Old(int i,uint id)=>new() { Kind="dungeon",DefinitionId="DUNGEON",Enabled=true,Dungeon=new() { FamilyId="family-6",RegionId="family-6/369413927:4/371902792:"+i,StageId=id },Settings=new() { RepeatCount=7,SettlementDelayMs=1234,DoNotClear=false } };
        check("catalog_theme_challenge_and_single_ancient_region_preserve_ten_choices",()=>
        {
            Require(catalog.Families[3].Name=="主题挑战");
            var ancient=catalog.Families[6].Regions.Where(r=>r.Name.Contains("太古秘境")).ToList();
            Require(ancient.Count==1 && ancient[0].Id==DungeonCatalogCompatibility.AncientRegionId);
            Require(ancient[0].Stages.Select(s=>s.Id).SequenceEqual(groups.SelectMany(g=>g)) && ancient[0].Stages.All(s=>s.Name.Contains("祭坛")));
        });
        check("ancient_all_ten_legacy_imports_keep_settings_order_and_roundtrip",()=>
        {
            var store=new WorkspaceStore(Path.Combine(root,"ancient-import"),catalog);var tasks=groups.SelectMany((g,i)=>g.Select(id=>Old(i,id))).ToList();
            var plan=new RoutinePlan { Tasks=tasks };var path=Path.Combine(root,"ancient-old-plan.json");File.WriteAllText(path,JsonSerializer.Serialize(plan,JsonFormat.Options));
            var imported=store.ImportPlan(path);new PlanValidator(catalog).RequireValid(imported);
            Require(imported.Tasks.Select(t=>t.Dungeon!.StageId).SequenceEqual(tasks.Select(t=>t.Dungeon!.StageId)));
            Require(imported.Tasks.All(t=>t.Dungeon!.RegionId==DungeonCatalogCompatibility.AncientRegionId && t.Settings.RepeatCount==7 && t.Settings.SettlementDelayMs==1234 && !t.Settings.DoNotClear && t.Enabled));
            store.ExportPlan(imported,Path.Combine(root,"ancient-new-plan.json"));Require(store.ImportPlan(Path.Combine(root,"ancient-new-plan.json")).Tasks.Count==10);
        });
        check("ancient_migrates_all_profiles_and_unsaved_farming_draft_on_load",()=>
        {
            var state=WorkspaceState.Create(catalog);state.ActivePlan.Tasks=[Old(0,groups[0][0])];state.ActiveProfile.FarmingDraft=Old(4,groups[4][1]);
            var second=WorkspaceState.Create(catalog).ActiveProfile;second.Plans[0].Tasks=[Old(1,groups[1][0])];state.Profiles.Add(second);
            var store=new WorkspaceStore(Path.Combine(root,"ancient-load"),catalog);Directory.CreateDirectory(store.DirectoryPath);File.WriteAllText(store.FilePath,JsonSerializer.Serialize(state,JsonFormat.Options));
            var migrated=store.Load();Require(migrated.Profiles.SelectMany(p=>p.Plans).SelectMany(p=>p.Tasks).Where(t=>t.Kind=="dungeon").All(t=>t.Dungeon!.RegionId==DungeonCatalogCompatibility.AncientRegionId));
            Require(migrated.ActiveProfile.FarmingDraft!.Dungeon!.RegionId==DungeonCatalogCompatibility.AncientRegionId && migrated.ActiveProfile.FarmingDraft.Dungeon.StageId==groups[4][1]);
            store.Save(migrated);Require(store.Load().ActivePlan.Tasks[0].InstanceId==state.ActivePlan.Tasks[0].InstanceId);
        });
        check("ancient_migration_never_repairs_wrong_family_child_or_unknown_region",()=>
        {
            var task=Old(0,groups[1][0]);var original=task.Dungeon!.RegionId;DungeonCatalogCompatibility.Normalize(task.Dungeon);Require(task.Dungeon.RegionId==original);
            task=Old(0,groups[0][0]);task.Dungeon!.FamilyId="family-0";DungeonCatalogCompatibility.Normalize(task.Dungeon);Require(task.Dungeon.RegionId==original);
            task=Old(0,groups[0][0]);task.Dungeon!.RegionId="future-region";DungeonCatalogCompatibility.Normalize(task.Dungeon);Require(task.Dungeon.RegionId=="future-region");
            var missingRegion=Old(0,groups[0][0]);missingRegion.Dungeon!.RegionId=null!;DungeonCatalogCompatibility.Normalize(missingRegion.Dungeon);Require(missingRegion.Dungeon.RegionId is null);
            try { new PlanValidator(catalog).RequireValid(new RoutinePlan { Tasks=[task] });throw new Exception("invalid selection accepted"); } catch(InvalidDataException) { }
        });
    }
}
