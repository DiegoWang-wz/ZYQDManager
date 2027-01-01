using Microsoft.EntityFrameworkCore;
using ZYQDManager.DataModels.Quotation;

namespace ZYQDManager.DataModels;

public class SqlServerDbContext : DbContext
{
    public SqlServerDbContext(DbContextOptions<SqlServerDbContext> options) : base(options)
    {
    }

    public DbSet<ZyqdUserProfileModel> UserProfiles => Set<ZyqdUserProfileModel>();
    public DbSet<ZyqdUserCustomerAssignModel> UserCustomerAssigns => Set<ZyqdUserCustomerAssignModel>();
    public DbSet<MotorLxModel> MotorLx => Set<MotorLxModel>();
    public DbSet<MotorGgModel> MotorGg => Set<MotorGgModel>();
    public DbSet<MotorCrModel> MotorCr => Set<MotorCrModel>();
    public DbSet<RemoteLxModel> RemoteLx => Set<RemoteLxModel>();
    public DbSet<RemoteGgModel> RemoteGg => Set<RemoteGgModel>();
    public DbSet<RemoteCrModel> RemoteCr => Set<RemoteCrModel>();
    public DbSet<ApprovalFlowModel> ApprovalFlows => Set<ApprovalFlowModel>();
    public DbSet<ProjectModel> Projects => Set<ProjectModel>();
    public DbSet<ProjectVersionModel> ProjectVersions => Set<ProjectVersionModel>();
    public DbSet<ProjectFlowLogModel> ProjectFlowLogs => Set<ProjectFlowLogModel>();
    public DbSet<EmployeeModel> Employees => Set<EmployeeModel>();
    public DbSet<OrgDepartmentModel> OrgDepartments => Set<OrgDepartmentModel>();
    public DbSet<ZyqdCotractBaseModel> CotractBases => Set<ZyqdCotractBaseModel>();
    public DbSet<ZyqdCotractPiModel> CotractPis => Set<ZyqdCotractPiModel>();
    public DbSet<ZyqdBalancePayTypeModel> BalancePayTypes => Set<ZyqdBalancePayTypeModel>();
    public DbSet<ZyqdClientPaymentModel> ClientPayments => Set<ZyqdClientPaymentModel>();
    public DbSet<ZyqdClientAliasModel> ClientAliases => Set<ZyqdClientAliasModel>();
    public DbSet<ZyqdCustomsAndPackingModel> CustomsAndPackings => Set<ZyqdCustomsAndPackingModel>();
    public DbSet<ZyqdDomesticContractModel> DomesticContracts => Set<ZyqdDomesticContractModel>();
    public DbSet<ZyqdDomesticContractItemModel> DomesticContractItems => Set<ZyqdDomesticContractItemModel>();
    public DbSet<ZyqdSirMainModel> SirMains => Set<ZyqdSirMainModel>();
    public DbSet<ZyqdSirDetailModel> SirDetails => Set<ZyqdSirDetailModel>();
    public DbSet<ZyqdSirSampleForFilingModel> SirSamples => Set<ZyqdSirSampleForFilingModel>();
    public DbSet<ZyqdSirItemTemplateModel> SirItemTemplates => Set<ZyqdSirItemTemplateModel>();
    public DbSet<ZyqdQuotationBaseMotorModel> QuotationBaseMotors => Set<ZyqdQuotationBaseMotorModel>();
    public DbSet<ZyqdQuotationBaseRemoteModel> QuotationBaseRemotes => Set<ZyqdQuotationBaseRemoteModel>();
    public DbSet<ZyqdQuotationBaseAccessoryModel> QuotationBaseAccessories => Set<ZyqdQuotationBaseAccessoryModel>();
    public DbSet<ZyqdQuotationBaseCbModel> QuotationBaseCbs => Set<ZyqdQuotationBaseCbModel>();
    public DbSet<ZyqdQuotationBasePrModel> QuotationBasePrs => Set<ZyqdQuotationBasePrModel>();
    public DbSet<ZyqdQuotationMainModel> QuotationMains => Set<ZyqdQuotationMainModel>();
    public DbSet<ZyqdQuotationDetailModel> QuotationDetails => Set<ZyqdQuotationDetailModel>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ZyqdUserProfileModel>(entity =>
        {
            entity.ToTable("ZYQD_UserProfile");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("ID").ValueGeneratedOnAdd();
            entity.HasIndex(e => e.EmpNo).IsUnique();
        });

        modelBuilder.Entity<ZyqdUserCustomerAssignModel>(entity =>
        {
            entity.ToTable("ZYQD_UserCustomerAssign");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).HasColumnName("ID").ValueGeneratedOnAdd();
            entity.HasIndex(e => new { e.EmpNo, e.CustomerCode }).IsUnique();
            entity.HasIndex(e => e.EmpNo);
            entity.HasIndex(e => e.CustomerCode);
        });

        modelBuilder.Entity<MotorLxModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Motor_LX");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Description).HasColumnName("Description");
            entity.Property(e => e.MotorFunction).HasColumnName("Function");
            entity.Property(e => e.SCRequirementUL).HasColumnName("SCRequirement_UL");
            entity.Property(e => e.SCRequirementCE).HasColumnName("SCRequirement_CE");
            entity.Property(e => e.SCRequirementFCC).HasColumnName("SCRequirement_FCC");
            entity.Property(e => e.SCRequirementROHS).HasColumnName("SCRequirement_ROHS");
        });

        modelBuilder.Entity<MotorGgModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Motor_GG");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Status).HasColumnName("Status");
            entity.Property(e => e.Description).HasColumnName("Description");
        });

        modelBuilder.Entity<MotorCrModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Motor_CR");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Status).HasColumnName("Status");
            entity.Property(e => e.Description).HasColumnName("Description");
        });

        modelBuilder.Entity<RemoteLxModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Remote_LX");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
        });

        modelBuilder.Entity<RemoteGgModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Remote_GG");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
        });

        modelBuilder.Entity<RemoteCrModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Remote_CR");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
        });

        modelBuilder.Entity<ApprovalFlowModel>(entity =>
        {
            entity.ToTable("T_ZYQD_ApprovalFlow");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Action).HasColumnName("Action");
        });

        modelBuilder.Entity<EmployeeModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Employee");
            entity.HasKey(e => e.EmpNo);
            entity.Property(e => e.EmpNo).HasMaxLength(20).ValueGeneratedNever();
            entity.Property(e => e.EmpName).HasMaxLength(50);
            entity.Property(e => e.Department).HasMaxLength(100);
            entity.Property(e => e.Position).HasMaxLength(50);
        });

        modelBuilder.Entity<OrgDepartmentModel>(entity => entity.ToTable("T_ZYQD_Org"));

        modelBuilder.Entity<ProjectModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Project");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.HasIndex(e => e.ProjectGuid).IsUnique();
            entity.Property(e => e.ProductType).HasMaxLength(50);
            entity.Property(e => e.ProjectNo).HasMaxLength(100);
            entity.Property(e => e.Status).HasMaxLength(50);
            entity.Property(e => e.DeleteFlag).HasMaxLength(1);
        });

        modelBuilder.Entity<ProjectVersionModel>(entity =>
        {
            entity.ToTable("T_ZYQD_ProjectVersion");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.HasIndex(e => new { e.ProjectGuid, e.VersionNo }).IsUnique();
            entity.Property(e => e.Status).HasMaxLength(50);
            entity.Property(e => e.PendingEmpNo).HasMaxLength(50);
            entity.Property(e => e.PendingRole).HasMaxLength(50);
            entity.Property(e => e.ManagerEmpNo).HasMaxLength(50);
            // 列是 TINYINT（省空间），实体是 int；必须显式指定 byte 转换，
            // 否则 EF 按 byte 物化再赋给 int 属性会抛 InvalidCastException（Byte → Int32）。
            entity.Property(e => e.CurrentNode).HasConversion<byte>();
            entity.HasIndex(e => new { e.CurrentNode, e.PendingEmpNo });
        });

        modelBuilder.Entity<ProjectFlowLogModel>(entity =>
        {
            entity.ToTable("T_ZYQD_ProjectFlowLog");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.ProjectGuid).HasMaxLength(50);
            entity.Property(e => e.VersionNo).HasMaxLength(20);
            entity.Property(e => e.NodeName).HasMaxLength(50);
            entity.Property(e => e.OperatorCode).HasMaxLength(50);
            entity.Property(e => e.RelatedCode).HasMaxLength(50);
            entity.Property(e => e.State).HasMaxLength(20);
            entity.Property(e => e.Remark).HasMaxLength(500);
            entity.Property(e => e.ChangeReason).HasMaxLength(500);
            // 流程记录表按「项目 + 版本 + 序号」整段取，索引照着这个走
            entity.HasIndex(e => new { e.ProjectGuid, e.VersionNo, e.Seq });
        });


        modelBuilder.Entity<ZyqdCotractBaseModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Cotract_Base");
            entity.HasKey(e => e.Id);
            // 新库该表 Id 为 IDENTITY，由 SQL Server 生成；图片路径仍写 /Img/...，不写老库
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
        });

        modelBuilder.Entity<ZyqdCotractPiModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Cotract_PI");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.DocumentGuid).HasColumnName("Guid");
            entity.Property(e => e.SignDate).HasColumnName("DATE");
        });

        modelBuilder.Entity<ZyqdCustomsAndPackingModel>(entity =>
        {
            entity.ToTable("T_ZYQD_CustomsAndPacking_List");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.DocumentGuid).HasColumnName("Guid");
        });

        modelBuilder.Entity<ZyqdDomesticContractModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Cotract_Domestic");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.DocumentGuid).HasColumnName("Guid");
            entity.HasIndex(e => e.DocumentGuid);
            entity.HasIndex(e => e.ContractNo);
            entity.HasIndex(e => e.CreateTime);
        });

        modelBuilder.Entity<ZyqdDomesticContractItemModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Cotract_Domestic_Item");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.DocumentGuid).HasColumnName("Guid");
            entity.HasIndex(e => e.DocumentGuid);
        });

        modelBuilder.Entity<ZyqdBalancePayTypeModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Balance_PayType");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Description).HasMaxLength(500);
            entity.Property(e => e.UpdatePerson).HasMaxLength(50);
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
        });

        modelBuilder.Entity<ZyqdClientPaymentModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Client_Payment");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.ClientNo).HasMaxLength(50);
            entity.Property(e => e.Deposit).HasMaxLength(50);
            entity.Property(e => e.UpdatePerson).HasMaxLength(50);
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
            entity.HasOne(e => e.BalancePayType)
                .WithMany()
                .HasForeignKey(e => e.BalancePayTypeId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ZyqdClientAliasModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Client_Alias");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.ClientNo).HasMaxLength(50);
            entity.Property(e => e.ClientName).HasMaxLength(200);
            entity.Property(e => e.MasterClientNo).HasMaxLength(50);
            entity.Property(e => e.Remark).HasMaxLength(500);
            entity.Property(e => e.CreatePerson).HasMaxLength(50);
            entity.Property(e => e.UpdatePerson).HasMaxLength(50);
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
        });

        modelBuilder.Entity<ZyqdSirMainModel>(entity =>
        {
            entity.ToTable("T_ZYQD_SIR_main");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
        });

        modelBuilder.Entity<ZyqdSirDetailModel>(entity =>
        {
            entity.ToTable("T_ZYQD_SIR_detail");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Ignore(e => e.Specification);
            entity.Ignore(e => e.Criteria);
            entity.Ignore(e => e.filling_type);
            entity.Ignore(e => e.GroupTitle);
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
        });

        modelBuilder.Entity<ZyqdSirItemTemplateModel>(entity =>
        {
            entity.ToTable("T_ZYQD_SIR_item_template");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
        });

        modelBuilder.Entity<ZyqdSirSampleForFilingModel>(entity =>
        {
            entity.ToTable("T_ZYQD_SIR_datail_SampleForFiling");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
        });

        ConfigureQuotationBase<ZyqdQuotationBaseMotorModel>(modelBuilder, "T_ZYQD_Quotation_Base_Motor");
        ConfigureQuotationBase<ZyqdQuotationBaseRemoteModel>(modelBuilder, "T_ZYQD_Quotation_Base_Remote");
        ConfigureQuotationBase<ZyqdQuotationBaseAccessoryModel>(modelBuilder, "T_ZYQD_Quotation_Base_Accessory");
        ConfigureQuotationBase<ZyqdQuotationBaseCbModel>(modelBuilder, "T_ZYQD_Quotation_Base_CB");
        ConfigureQuotationBase<ZyqdQuotationBasePrModel>(modelBuilder, "T_ZYQD_Quotation_Base_PR");

        modelBuilder.Entity<ZyqdQuotationMainModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Quotation_main");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.DATE).HasColumnName("DATE");
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
            entity.HasIndex(e => e.guid).IsUnique();
        });

        modelBuilder.Entity<ZyqdQuotationDetailModel>(entity =>
        {
            entity.ToTable("T_ZYQD_Quotation_detail");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
            entity.Property(e => e.Qty).HasPrecision(18, 4);
            entity.Property(e => e.Price).HasPrecision(18, 4);
            entity.Property(e => e.Discount).HasPrecision(18, 4);
            entity.Property(e => e.Amount).HasPrecision(18, 4);
            entity.Property(e => e.Qty2).HasPrecision(18, 4);
            entity.Property(e => e.Price2).HasPrecision(18, 4);
            entity.Property(e => e.Discount2).HasPrecision(18, 4);
            entity.Property(e => e.Amount2).HasPrecision(18, 4);
            entity.Property(e => e.Qty3).HasPrecision(18, 4);
            entity.Property(e => e.Price3).HasPrecision(18, 4);
            entity.Property(e => e.Discount3).HasPrecision(18, 4);
            entity.Property(e => e.Amount3).HasPrecision(18, 4);
            entity.Property(e => e.Qty4).HasPrecision(18, 4);
            entity.Property(e => e.Price4).HasPrecision(18, 4);
            entity.Property(e => e.Discount4).HasPrecision(18, 4);
            entity.Property(e => e.Amount4).HasPrecision(18, 4);
            entity.HasIndex(e => e.main_guid);
            entity.Property(e => e.deleteSigh).HasMaxLength(1);
        });
    }

    private static void ConfigureQuotationBase<T>(ModelBuilder modelBuilder, string tableName)
        where T : QuotationBaseEntity
    {
        modelBuilder.Entity<T>(entity =>
        {
            entity.ToTable(tableName);
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Id).ValueGeneratedOnAdd();
        });
    }
}
