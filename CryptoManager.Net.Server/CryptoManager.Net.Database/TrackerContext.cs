using CryptoManager.Net.Database.Models;
using CryptoManager.Net.Database.Projections;
using Microsoft.EntityFrameworkCore;

namespace CryptoManager.Net.Database
{
    public class TrackerContext : DbContext
    {
        public DbSet<ExchangeSymbol> Symbols { get; set; }
        public DbSet<FiatPrice> FiatPrices { get; set; }
        public DbSet<ExchangeAsset> ExchangeAssets { get; set; }
        public DbSet<Asset> Assets { get; set; }
        public DbSet<User> Users { get; set; }
        public DbSet<UserQuickViewConfiguration> UserQuickViewConfigurations { get; set; }
        public DbSet<RefreshToken> RefreshTokens { get; set; }
        public DbSet<UserToken> UserTokens { get; set; }
        public DbSet<UserApiKey> UserApiKeys { get; set; }
        public DbSet<UserUpdate> UserUpdates { get; set; }
        public DbSet<UserBalance> UserBalances { get; set; }
        public DbSet<UserExternalBalance> UserExternalBalances { get; set; }
        public DbSet<UserOrder> UserOrders { get; set; }
        public DbSet<UserTrade> UserTrades { get; set; }
        public DbSet<UserValuation> UserValuations { get; set; }
        public DbSet<CopyGroup> CopyGroups { get; set; }
        public DbSet<CopyLink> CopyLinks { get; set; }
        public DbSet<CopyTrade> CopyTrades { get; set; }
        public DbSet<MasterTrade> MasterTrades { get; set; }
        public DbSet<CopyLinkSymbolBlock> CopyLinkSymbolBlocks { get; set; }
        public DbSet<CopySymbolMapping> CopySymbolMappings { get; set; }
        public DbSet<CopyJournalEntry> CopyJournalEntries { get; set; }
        public DbSet<ProcessedMasterEvent> ProcessedMasterEvents { get; set; }
        public DbSet<FuturesTrade> FuturesTrades { get; set; }
        public DbSet<FuturesTrailingTp> FuturesTrailingTps { get; set; }
        public DbSet<SimulatorPlan> SimulatorPlans { get; set; }
        public DbSet<SimulatorPlanEntry> SimulatorPlanEntries { get; set; }
        public DbSet<SimulatorPosition> SimulatorPositions { get; set; }
        public DbSet<SimulatorBalance> SimulatorBalances { get; set; }
        public DbSet<SimulatorOrder> SimulatorOrders { get; set; }
        public DbSet<SignalSource> SignalSources { get; set; }
        public DbSet<ProcessedSignalEvent> ProcessedSignalEvents { get; set; }
        public DbSet<SignalJournalEntry> SignalJournalEntries { get; set; }
        public DbSet<SignalGroup> SignalGroups { get; set; }
        public DbSet<SignalLink> SignalLinks { get; set; }
        public DbSet<SignalLinkSymbolBlock> SignalLinkSymbolBlocks { get; set; }
        public DbSet<SignalPosition> SignalPositions { get; set; }
        public DbSet<SignalTrade> SignalTrades { get; set; }
        public DbSet<SignalPendingApproval> SignalPendingApprovals { get; set; }
        public DbSet<TelegramPollState> TelegramPollStates { get; set; }
        public DbSet<TelegramParseTemplate> TelegramParseTemplates { get; set; }
        public DbSet<TelegramParserTestCase> TelegramParserTestCases { get; set; }
        public DbSet<SignalCorrelationPendingApproval> SignalCorrelationPendingApprovals { get; set; }

        protected TrackerContext()
        {
        }

        public TrackerContext(DbContextOptions<TrackerContext> options) : base(options)
        {
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UserTrade>().ToTable("UserTrade"); // Temp

            modelBuilder.Entity<ExternalBalanceValue>(entity => { entity.HasNoKey(); entity.ToView(null); });
            modelBuilder.Entity<ExchangeBalanceValue>(entity => { entity.HasNoKey(); entity.ToView(null); });
            modelBuilder.Entity<ExchangeUserValue>(entity => { entity.HasNoKey(); entity.ToView(null); });

            modelBuilder.Entity<ExchangeSymbol>().HasIndex(x => x.UpdateTime).IncludeProperties(x => new { x.Exchange, x.BaseAsset });
            modelBuilder.Entity<ExchangeAsset>().HasIndex(x => x.Exchange).IncludeProperties(x => new { x.Value, x.Asset });
            modelBuilder.Entity<ExchangeAsset>().HasIndex(x => x.AssetType).IncludeProperties(x => new { x.Value, x.Volume, x.ChangePercentage, x.Asset });

            modelBuilder.Entity<UserApiKey>().HasIndex(x => new { x.UserId, x.Exchange }).IsUnique().HasFilter("[IsDefault] = 1");

            modelBuilder.Entity<SignalSource>().HasIndex(x => new { x.UserId, x.Label }).IsUnique();

            modelBuilder.Entity<CopyGroup>()
                .HasOne(x => x.MasterAccount)
                .WithMany()
                .HasForeignKey(x => x.MasterAccountId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CopyLink>()
                .HasOne(x => x.ChildAccount)
                .WithMany()
                .HasForeignKey(x => x.ChildAccountId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CopyLink>()
                .HasOne(x => x.CopyGroup)
                .WithMany(x => x.Links)
                .HasForeignKey(x => x.CopyGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CopyTrade>()
                .HasOne(x => x.CopyLink)
                .WithMany(x => x.Trades)
                .HasForeignKey(x => x.CopyLinkId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<MasterTrade>()
                .HasOne(x => x.CopyGroup)
                .WithMany()
                .HasForeignKey(x => x.CopyGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CopyLinkSymbolBlock>()
                .HasOne(x => x.CopyLink)
                .WithMany()
                .HasForeignKey(x => x.CopyLinkId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CopyJournalEntry>()
                .HasOne(x => x.CopyGroup)
                .WithMany()
                .HasForeignKey(x => x.CopyGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<CopyJournalEntry>()
                .HasOne(x => x.CopyTrade)
                .WithMany(x => x.JournalEntries)
                .HasForeignKey(x => x.CopyTradeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CopyJournalEntry>()
                .HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CopyGroup>()
                .HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<CopySymbolMapping>()
                .HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<ProcessedMasterEvent>()
                .HasOne(x => x.CopyGroup)
                .WithMany()
                .HasForeignKey(x => x.CopyGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<ProcessedSignalEvent>()
                .HasOne(x => x.SignalSource)
                .WithMany()
                .HasForeignKey(x => x.SignalSourceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalJournalEntry>()
                .HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalJournalEntry>()
                .HasOne(x => x.SignalSource)
                .WithMany()
                .HasForeignKey(x => x.SignalSourceId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalGroup>()
                .HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalGroup>()
                .HasOne(x => x.SignalSource)
                .WithMany()
                .HasForeignKey(x => x.SignalSourceId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalLink>()
                .HasOne(x => x.SignalGroup)
                .WithMany(x => x.Links)
                .HasForeignKey(x => x.SignalGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalLink>()
                .HasOne(x => x.ChildApiKey)
                .WithMany()
                .HasForeignKey(x => x.ChildApiKeyId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalLinkSymbolBlock>()
                .HasOne(x => x.SignalLink)
                .WithMany(x => x.SymbolBlocks)
                .HasForeignKey(x => x.SignalLinkId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalJournalEntry>()
                .HasOne(x => x.SignalGroup)
                .WithMany()
                .HasForeignKey(x => x.SignalGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalPosition>()
                .HasOne(x => x.SignalGroup)
                .WithMany()
                .HasForeignKey(x => x.SignalGroupId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalTrade>()
                .HasOne(x => x.SignalLink)
                .WithMany()
                .HasForeignKey(x => x.SignalLinkId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalTrade>()
                .HasOne(x => x.SignalPosition)
                .WithMany(x => x.Trades)
                .HasForeignKey(x => x.SignalPositionId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalJournalEntry>()
                .HasOne(x => x.SignalTrade)
                .WithMany(x => x.JournalEntries)
                .HasForeignKey(x => x.SignalTradeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<SignalPendingApproval>()
                .HasOne(x => x.SignalTrade)
                .WithMany()
                .HasForeignKey(x => x.SignalTradeId)
                .OnDelete(DeleteBehavior.Restrict);

            modelBuilder.Entity<TelegramParseTemplate>()
                .HasOne(x => x.SignalSource)
                .WithMany()
                .HasForeignKey(x => x.SignalSourceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<TelegramParserTestCase>()
                .HasOne(x => x.SignalSource)
                .WithMany()
                .HasForeignKey(x => x.SignalSourceId)
                .OnDelete(DeleteBehavior.Cascade);

            modelBuilder.Entity<SignalCorrelationPendingApproval>()
                .HasOne(x => x.SignalGroup)
                .WithMany()
                .HasForeignKey(x => x.SignalGroupId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
